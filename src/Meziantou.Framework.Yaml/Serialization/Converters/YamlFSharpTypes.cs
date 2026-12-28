using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Recognizes the types of F#, by name so that the library does not depend on FSharp.Core.</summary>
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
internal static class YamlFSharpTypes
{
    private const string OptionName = "Microsoft.FSharp.Core.FSharpOption`1";
    private const string ValueOptionName = "Microsoft.FSharp.Core.FSharpValueOption`1";
    private const string ListName = "Microsoft.FSharp.Collections.FSharpList`1";

    // The values of SourceConstructFlags
    private const int KindMask = 31;
    private const int SumType = 1;
    private const int NonPublicRepresentation = 32;

    public static bool IsOption(Type type)
        => type.IsGenericType && type.GetGenericTypeDefinition().FullName is OptionName or ValueOptionName;

    /// <summary>Gets the method that creates an F# list, which has no public constructor, from its elements.</summary>
    public static MethodInfo? GetListFactory(Type type)
    {
        if (!type.IsGenericType || type.GetGenericTypeDefinition().FullName is not ListName)
            return null;

        return type.Assembly.GetType("Microsoft.FSharp.Collections.ListModule", throwOnError: true)!
            .GetMethod("OfSeq")!
            .MakeGenericMethod(type.GetGenericArguments());
    }

    /// <summary>Gets whether the type is a discriminated union, or one of the types that the compiler generates for its cases.</summary>
    public static bool IsUnion(Type type, [NotNullWhen(true)] out Assembly? fsharpCore, out bool isPrivate)
    {
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            foreach (var attribute in current.GetCustomAttributesData())
            {
                if (attribute.AttributeType.FullName is "Microsoft.FSharp.Core.CompilationMappingAttribute" &&
                    attribute.ConstructorArguments is [{ Value: int flags }, ..] &&
                    (flags & KindMask) is SumType)
                {
                    fsharpCore = attribute.AttributeType.Assembly;
                    isPrivate = (flags & NonPublicRepresentation) != 0;
                    return true;
                }
            }
        }

        fsharpCore = null;
        isPrivate = false;
        return false;
    }
}
