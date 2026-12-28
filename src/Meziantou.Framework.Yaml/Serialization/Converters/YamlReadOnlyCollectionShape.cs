using System.Collections;
using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>
/// Recognizes the custom collections that cannot be filled once created: the types that implement
/// <see cref="IReadOnlyDictionary{TKey, TValue}"/>, <see cref="IDictionary{TKey, TValue}"/> or <see cref="IEnumerable{T}"/>
/// and whose content does not come from their members.
/// </summary>
/// <remarks>The source generator applies the same rules in <c>YamlSerializerContextGenerator.ReadOnlyCollections.cs</c>.</remarks>
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used by reflection-based serialization. NativeAOT/trimming scenarios should use source-generated metadata.")]
internal static class YamlReadOnlyCollectionShape
{
    public const string UnsupportedReason = "it is enumerable, but it is not a supported collection and none of its members can be read back, so its elements would be lost. Implement a single IEnumerable<T>, use a supported collection, or register a converter.";

    /// <summary>Matches a dictionary. <paramref name="constructor"/> is null when the type cannot be created from its entries.</summary>
    public static bool TryGetDictionary(Type type, [NotNullWhen(true)] out Type? keyType, [NotNullWhen(true)] out Type? valueType, out ConstructorInfo? constructor)
    {
        keyType = null;
        valueType = null;
        constructor = null;
        if (!typeof(IEnumerable).IsAssignableFrom(type))
            return false;

        var interfaceType = GetSingleInterface(type, typeof(IReadOnlyDictionary<,>)) ?? GetSingleInterface(type, typeof(IDictionary<,>));
        if (interfaceType is null)
            return false;

        var arguments = interfaceType.GetGenericArguments();
        constructor = GetContentConstructor(type,
        [
            typeof(IReadOnlyDictionary<,>).MakeGenericType(arguments),
            typeof(IDictionary<,>).MakeGenericType(arguments),
            typeof(Dictionary<,>).MakeGenericType(arguments),
            typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(arguments)),
#pragma warning disable RS0030 // The constructor of the F# map accepts the tuples of F#, which are Tuple<T1, T2>
            typeof(IEnumerable<>).MakeGenericType(typeof(Tuple<,>).MakeGenericType(arguments)),
#pragma warning restore RS0030
        ]);

        if (IsSerializedAsObject(type, constructor))
            return false;

        keyType = arguments[0];
        valueType = arguments[1];
        return true;
    }

    /// <summary>Matches a sequence. <paramref name="constructor"/> is null when the type cannot be created from its elements.</summary>
    public static bool TryGetSequence(Type type, [NotNullWhen(true)] out Type? elementType, out ConstructorInfo? constructor)
    {
        elementType = null;
        constructor = null;
        if (GetSingleInterface(type, typeof(IEnumerable<>)) is not { } interfaceType)
            return false;

        var element = interfaceType.GetGenericArguments()[0];
        constructor = GetContentConstructor(type,
        [
            typeof(IEnumerable<>).MakeGenericType(element),
            typeof(IReadOnlyCollection<>).MakeGenericType(element),
            typeof(IReadOnlyList<>).MakeGenericType(element),
            typeof(ICollection<>).MakeGenericType(element),
            typeof(IList<>).MakeGenericType(element),
            typeof(List<>).MakeGenericType(element),
            element.MakeArrayType(),
        ]);

        if (IsSerializedAsObject(type, constructor))
            return false;

        elementType = element;
        return true;
    }

    /// <summary>Gets whether an enumerable type can be written as a mapping of its members without losing its content.</summary>
    public static bool IsSerializedAsObject(Type type, ConstructorInfo? contentConstructor)
    {
        if (IsPolymorphic(type) || HasSettableMember(type))
            return true;

        var properties = GetProperties(type)
            .Where(property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0 && !IsIgnored(type, property))
            .ToArray();

        // The parameter that receives the content is not a member, so the content is not in the members. The types are
        // compared, as the parameter of a dictionary can have the name of its Values property.
        if (contentConstructor is not null &&
            contentConstructor.GetParameters()[0] is var contentParameter &&
            !properties.Any(property => IsSameName(property, contentParameter) && (contentParameter.ParameterType.IsAssignableFrom(property.PropertyType) || property.PropertyType.IsAssignableFrom(contentParameter.ParameterType))))
        {
            return false;
        }

        return !type.IsAbstract && type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Any(constructor =>
            (constructor.IsPublic || constructor.IsDefined(typeof(YamlConstructorAttribute), inherit: false)) &&
            constructor.GetParameters() is { Length: > 0 } parameters &&
            parameters.All(parameter => properties.Any(property => IsSameName(property, parameter))));

        static bool IsSameName(PropertyInfo property, ParameterInfo parameter) => string.Equals(property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasSettableMember(Type type)
    {
        foreach (var property in GetProperties(type))
        {
            if (property.GetIndexParameters().Length != 0 || IsIgnored(type, property))
                continue;

            if (property.IsDefined(typeof(YamlExtensionDataAttribute), inherit: true))
                return true;

            var isIncluded = property.IsDefined(typeof(YamlIncludeAttribute), inherit: true);
            if (property.GetMethod is null || (!property.GetMethod.IsPublic && !isIncluded))
                continue;

            if ((property.SetMethod is { } setMethod && (setMethod.IsPublic || isIncluded)) ||
                property.GetCustomAttribute<YamlObjectCreationHandlingAttribute>(inherit: true) is not null)
            {
                return true;
            }
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (!IsIgnored(type, field) &&
                (field.IsDefined(typeof(YamlExtensionDataAttribute), inherit: false) || (!field.IsInitOnly && field.IsDefined(typeof(YamlIncludeAttribute), inherit: false))))
            {
                return true;
            }
        }

        return type.IsDefined(typeof(YamlObjectCreationHandlingAttribute), inherit: false);
    }

    private static IEnumerable<PropertyInfo> GetProperties(Type type)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        IEnumerable<PropertyInfo> properties = type.GetProperties(Flags);
        if (type.IsInterface)
        {
            properties = properties.Concat(type.GetInterfaces().SelectMany(static interfaceType => interfaceType.GetProperties(Flags)));
        }

        // The properties of a ref struct type are not members, see YamlObjectConverter
        return properties.Where(static property => !property.PropertyType.IsByRefLike);
    }

    private static bool IsIgnored(Type type, MemberInfo member)
    {
        var attribute = member.GetCustomAttribute<YamlIgnoreAttribute>(inherit: true) ?? type.GetCustomAttribute<YamlIgnoreAttribute>(inherit: true);
        return attribute?.Condition is YamlIgnoreCondition.Always or YamlIgnoreCondition.WhenReading;
    }

    private static bool IsPolymorphic(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (HasPolymorphismAttribute(current))
                return true;
        }

        return type.GetInterfaces().Any(HasPolymorphismAttribute);

        static bool HasPolymorphismAttribute(Type type)
            => type.IsDefined(typeof(YamlPolymorphicAttribute), inherit: false) || type.IsDefined(typeof(YamlDerivedTypeAttribute), inherit: false);
    }

    private static Type? GetSingleInterface(Type type, Type definition)
    {
        Type? result = null;
        foreach (var interfaceType in type.GetInterfaces())
        {
            if (!interfaceType.IsGenericType || interfaceType.GetGenericTypeDefinition() != definition)
                continue;

            if (result is not null)
                return null;

            result = interfaceType;
        }

        return result;
    }

    private static ConstructorInfo? GetContentConstructor(Type type, ReadOnlySpan<Type> parameterTypes)
    {
        if (type.IsAbstract)
            return null;

        foreach (var parameterType in parameterTypes)
        {
            foreach (var constructor in type.GetConstructors())
            {
                if (constructor.GetParameters() is [var parameter] && parameter.ParameterType == parameterType)
                    return constructor;
            }
        }

        return null;
    }
}
