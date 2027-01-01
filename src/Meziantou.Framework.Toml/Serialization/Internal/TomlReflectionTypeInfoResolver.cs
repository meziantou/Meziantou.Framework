using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.Serialization.Converters;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Serialization.Internal;

[RequiresUnreferencedCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
[RequiresDynamicCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
internal static class TomlReflectionTypeInfoResolver
{
    public static TomlTypeInfo? TryCreateTypeInfo(Type type, TomlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(options);

        if (!IsSupportedPocoType(type))
        {
            return null;
        }

        var mappingOrder = type.GetCustomAttribute<TomlMappingOrderAttribute>(inherit: true)?.Policy ?? options.MappingOrder;
        var dottedKeyHandling = type.GetCustomAttribute<TomlDottedKeyHandlingAttribute>(inherit: true)?.Handling;
        var constructor = SelectConstructor(type, out var constructorError);

        // A value read from TOML can be passed with 'in', but not to a 'ref' or 'out' parameter
        if (constructor?.GetParameters().FirstOrDefault(static parameter => parameter.ParameterType.IsByRef && (parameter.IsOut || !parameter.IsIn)) is { } byRefParameter)
        {
            constructorError = $"Constructor parameter '{byRefParameter.Name}' on type '{type.FullName}' is passed with 'ref' or 'out', which a TOML value cannot be.";
            constructor = null;
        }

        // Like System.Text.Json, a constructor with [SetsRequiredMembers] makes the C# required modifier optional
        var honorRequiredModifier = constructor?.IsDefined(typeof(SetsRequiredMembersAttribute), inherit: false) != true;
        var members = CollectMembers(type, options, mappingOrder, honorRequiredModifier);

        return new ReflectionObjectTomlTypeInfo(type, options, members, constructor, constructorError, dottedKeyHandling);
    }

    // A type without a constructor to use can still be serialized, like in generated code, so the error is only reported
    // when a value is read
    private static ConstructorInfo? SelectConstructor(Type type, out string? error)
    {
        error = null;
        if (type.IsAbstract)
        {
            // Abstract base types can participate in polymorphic graphs even though they can't be instantiated. Without
            // polymorphism, reading one is an error of the model, like an interface without metadata.
            error = $"Type '{type.FullName}' is abstract and cannot be created. Configure its derived types with [TomlDerivedType].";
            return null;
        }

        var ctors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        ConstructorInfo? annotated = null;

        for (var i = 0; i < ctors.Length; i++)
        {
            var ctor = ctors[i];
            if (!ctor.IsDefined(typeof(TomlConstructorAttribute), inherit: true))
            {
                continue;
            }

            if (annotated is not null)
            {
                error = $"Multiple constructors on type '{type.FullName}' are annotated with [TomlConstructor].";
                return null;
            }

            annotated = ctor;
        }

        // Like System.Text.Json, a struct without an annotated constructor is created with its parameterless constructor
        if (annotated is not null || type.IsValueType)
        {
            return annotated;
        }

        var parameterless = type.GetConstructor(Type.EmptyTypes);
        if (parameterless is not null)
        {
            return parameterless;
        }

        var publicCtors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public);
        if (publicCtors.Length == 1)
        {
            return publicCtors[0];
        }

        error = $"No suitable constructor could be selected for type '{type.FullName}'.";
        return null;
    }

    private static bool IsSupportedPocoType(Type type)
    {
        if (type.IsPrimitive || type.IsEnum)
        {
            return false;
        }

        if (type == typeof(string) || type == typeof(object))
        {
            return false;
        }

        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return false;
        }

        if (type.IsArray)
        {
            return false;
        }

        if (type.IsGenericTypeDefinition)
        {
            return false;
        }

        // Note: Type.IsByRefLike is not available on netstandard2.0.
        return type.IsClass || (type.IsValueType && !type.IsByRefLike);
    }

    // A member hidden with 'new' by a member of the same name in a derived type is not serialized, like in System.Text.Json
    // and the source generator. Only a member that could be serialized hides: a private 'new' member does not.
    private static T[] RemoveHiddenMembers<T>(T[] members)
        where T : MemberInfo
    {
        return Array.FindAll(members, member => !Array.Exists(members, other =>
            !ReferenceEquals(other, member) &&
            string.Equals(other.Name, member.Name, StringComparison.Ordinal) &&
            other.DeclaringType!.IsSubclassOf(member.DeclaringType!) &&
            CanHideBaseMember(other)));
    }

    private static bool HidesMember(MemberInfo other, MemberInfo member)
    {
        return !ReferenceEquals(other, member) &&
            string.Equals(other.Name, member.Name, StringComparison.Ordinal) &&
            other.DeclaringType!.IsSubclassOf(member.DeclaringType!) &&
            CanHideBaseMember(other);
    }

    private static bool CanHideBaseMember(MemberInfo member)
    {
        return member switch
        {
            // An indexer is named Item, or the name of its [IndexerName], but it does not hide a property with that name
            PropertyInfo property => property.GetIndexParameters().Length == 0 && (property.GetMethod?.IsPublic == true || property.SetMethod?.IsPublic == true || HasIncludeAttribute(property)),
            FieldInfo field => field.IsPublic || HasIncludeAttribute(field),
            _ => true,
        };
    }

    // Type.GetProperties and Type.GetFields do not return the private members of the base types, which [TomlInclude] can
    // select, as in generated code
    private static PropertyInfo[] GetInstanceProperties(Type type)
    {
        var properties = new List<PropertyInfo>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            properties.AddRange(current.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        }

        return RemoveHiddenMembers(properties.ToArray());
    }

    private static FieldInfo[] GetInstanceFields(Type type)
    {
        var fields = new List<FieldInfo>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            fields.AddRange(current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        }

        return RemoveHiddenMembers(fields.ToArray());
    }

    private static List<MemberModel> CollectMembers(Type type, TomlSerializerOptions options, TomlMappingOrderPolicy mappingOrder, bool honorRequiredModifier)
    {
        var properties = GetInstanceProperties(type);
        var members = new List<MemberModel>(properties.Length);
        var typeObjectCreationHandling = GetObjectCreationHandling(type, options);
        var nullabilityContext = CreateNullabilityContext(options);

        foreach (var property in properties)
        {
            if (property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            if (property.GetMethod is null || property.GetMethod.GetParameters().Length != 0)
            {
                continue;
            }

            // A ref-returning property is not serialized, like in generated code
            if (property.PropertyType.IsByRef)
            {
                continue;
            }

            if (!property.GetMethod.IsPublic && !HasIncludeAttribute(property))
            {
                continue;
            }

            var ignore = GetIgnoreBehavior(property);
            if (ignore.IgnoreAlways)
            {
                continue;
            }

            var name = GetSerializedName(property, property.Name, options);
            if (name is null)
            {
                continue;
            }

            var hasSetter = property.SetMethod is not null && (property.SetMethod.IsPublic || HasIncludeAttribute(property));

            // The accessors of a property of a class are called through delegates, which read and write a value type without
            // boxing it. Like generated code and System.Text.Json, an exception thrown by an accessor is not wrapped.
            var accessor = PropertyAccessor.TryCreate(type, property, hasSetter);
            Func<object, object?> getter = accessor is not null
                ? accessor.GetValue
                : instance => property.GetValue(instance, BindingFlags.DoNotWrapExceptions, binder: null, index: null, culture: null);
            Action<object, object?>? setter = null;
            if (hasSetter)
            {
                setter = accessor is not null
                    ? accessor.SetValue
                    : (instance, value) => property.SetValue(instance, value, BindingFlags.DoNotWrapExceptions, binder: null, index: null, culture: null);
            }

            // A property without an accessible setter is read-only; an init accessor makes it writable
            var writeIgnoreCondition = setter is null && options.IgnoreReadOnlyProperties ? TomlIgnoreCondition.WhenWriting : ignore.WriteIgnoreCondition;

            members.Add(new MemberModel(
                property,
                name,
                property.PropertyType,
                getter,
                setter,
                GetOrder(property),
                writeIgnoreCondition,
                ignore.IgnoreOnRead,
                GetDefaultValue(property.PropertyType),
                GetObjectCreationHandling(property, typeObjectCreationHandling),
                HasExplicitObjectCreationHandling(property),
                HasSingleOrArrayAttribute(property),
                IsRequired(property, honorRequiredModifier),
                IsExtensionData(property),
                CreateFormattingMetadata(property, property.PropertyType),
                TryCreateMemberConverter(property, property.PropertyType, options),
                DisallowNullOnSerialize: DisallowNull(property.PropertyType, nullabilityContext?.Create(property).ReadState),
                DisallowNullOnDeserialize: DisallowNull(property.PropertyType, nullabilityContext?.Create(property).WriteState),
                Accessor: accessor));
        }

        var fields = GetInstanceFields(type);
        foreach (var field in fields)
        {
            if (!HasIncludeAttribute(field) && !(options.IncludeFields && field.IsPublic))
            {
                continue;
            }

            var ignore = GetIgnoreBehavior(field);
            if (ignore.IgnoreAlways)
            {
                continue;
            }

            var name = GetSerializedName(field, field.Name, options);
            if (name is null)
            {
                continue;
            }

            Action<object, object?>? setter = null;
            if (!field.IsInitOnly && !field.IsLiteral)
            {
                setter = (instance, value) => field.SetValue(instance, value);
            }

            var writeIgnoreCondition = field.IsInitOnly && options.IgnoreReadOnlyFields ? TomlIgnoreCondition.WhenWriting : ignore.WriteIgnoreCondition;

            members.Add(new MemberModel(
                field,
                name,
                field.FieldType,
                instance => field.GetValue(instance),
                setter,
                GetOrder(field),
                writeIgnoreCondition,
                ignore.IgnoreOnRead,
                GetDefaultValue(field.FieldType),
                GetObjectCreationHandling(field, typeObjectCreationHandling),
                HasExplicitObjectCreationHandling(field),
                HasSingleOrArrayAttribute(field),
                IsRequired(field, honorRequiredModifier),
                IsExtensionData(field),
                CreateFormattingMetadata(field, field.FieldType),
                TryCreateMemberConverter(field, field.FieldType, options),
                DisallowNullOnSerialize: DisallowNull(field.FieldType, nullabilityContext?.Create(field).ReadState),
                DisallowNullOnDeserialize: DisallowNull(field.FieldType, nullabilityContext?.Create(field).WriteState)));
        }

        // A field hiding a base property, or a property hiding a base field, hides it like a member of the same kind, whether
        // or not it is serialized
        members.RemoveAll(member =>
            Array.Exists(properties, other => HidesMember(other, member.Member)) ||
            Array.Exists(fields, other => HidesMember(other, member.Member)));

        return OrderMembers(members, mappingOrder);
    }

    private static bool HasIncludeAttribute(MemberInfo member)
    {
        return member.IsDefined(typeof(TomlIncludeAttribute), inherit: true);
    }

    private static bool IsRequired(MemberInfo member, bool honorRequiredModifier)
    {
        if (honorRequiredModifier && member.IsDefined(typeof(RequiredMemberAttribute), inherit: false))
        {
            return true;
        }

        return member.IsDefined(typeof(TomlRequiredAttribute), inherit: true);
    }

    private static bool IsExtensionData(MemberInfo member)
    {
        return member.IsDefined(typeof(TomlExtensionDataAttribute), inherit: true);
    }

    private static TomlPropertyMetadata? CreateFormattingMetadata(MemberInfo member, Type memberType)
    {
        TomlPropertyMetadata? metadata = null;

        var tableArrayStyle = member.GetCustomAttribute<TomlTableArrayStyleAttribute>(inherit: true);
        if (tableArrayStyle is not null)
        {
            metadata ??= new TomlPropertyMetadata();
            metadata.TableArrayStyle = tableArrayStyle.Style;
        }

        var inlineTable = member.GetCustomAttribute<TomlInlineTableAttribute>(inherit: true);
        if (inlineTable is not null)
        {
            metadata ??= new TomlPropertyMetadata();
            metadata.InlineTablePolicy = inlineTable.Policy;
        }

        var stringStyle = member.GetCustomAttribute<TomlStringStyleAttribute>(inherit: true);
        if (stringStyle is not null)
        {
            if (memberType != typeof(string))
            {
                throw TomlException.CreateConfigurationError($"[TomlStringStyle] can only be applied to string members. Member '{member.Name}' is of type '{memberType.FullName}'.");
            }

            metadata ??= new TomlPropertyMetadata();
            metadata.StringStyle = stringStyle.Style;
            metadata.PreferLiteralWhenNoEscapes = ToNullableBool(stringStyle.PreferLiteralWhenNoEscapes);
            metadata.AllowHexEscapes = ToNullableBool(stringStyle.AllowHexEscapes);
        }

        return metadata;
    }

    private static bool? ToNullableBool(TomlBooleanPreference preference)
        => preference switch
        {
            TomlBooleanPreference.True => true,
            TomlBooleanPreference.False => false,
            _ => null,
        };

    private static TomlConverter? TryCreateMemberConverter(MemberInfo member, Type memberType, TomlSerializerOptions options)
    {
        var tomlConverter = member.GetCustomAttribute<TomlConverterAttribute>(inherit: true);
        if (tomlConverter is not null)
        {
            return CreateConverterFromAttribute(tomlConverter.ConverterType, memberType, options);
        }

        return null;
    }

    private static TomlConverter CreateConverterFromAttribute(Type converterType, Type typeToConvert, TomlSerializerOptions options)
    {
        if (!typeof(TomlConverter).IsAssignableFrom(converterType))
        {
            throw TomlException.CreateConfigurationError($"Converter type '{converterType.FullName}' must derive from '{typeof(TomlConverter).FullName}'.");
        }

        if (converterType.GetConstructor(Type.EmptyTypes) is null)
        {
            throw TomlException.CreateConfigurationError($"Converter type '{converterType.FullName}' must declare a public parameterless constructor.");
        }

        TomlConverter converter;
        try
        {
            // Like generated code, the exception of the constructor is not wrapped
            converter = (TomlConverter)Activator.CreateInstance(converterType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.CreateInstance | BindingFlags.DoNotWrapExceptions, binder: null, args: null, culture: null)!;
        }
        catch (Exception ex)
        {
            throw TomlException.CreateConfigurationError($"Failed to create converter '{converterType.FullName}'.", ex);
        }

        return TomlTypeInfoResolverPipeline.ResolveAttributeConverter(converter, typeToConvert, options);
    }

    private static object? ReadWithConverter(TomlReader reader, TomlConverter converter, Type typeToConvert)
    {
        return TomlConverterHelper.Read(reader, converter, typeToConvert);
    }

    private static bool TryGetExtensionDataValueType(Type dictionaryType, out Type valueType)
    {
        valueType = typeof(object);

        // Extension data requires string keys (System.Text.Json parity).
        // We intentionally do not accept non-generic IDictionary since it cannot express a string-key invariant.
        var interfaces = dictionaryType.GetInterfaces();
        for (var i = -1; i < interfaces.Length; i++)
        {
            var iface = i < 0 ? dictionaryType : interfaces[i];
            if (!iface.IsGenericType)
            {
                continue;
            }

            var definition = iface.GetGenericTypeDefinition();
            if (definition != typeof(IDictionary<,>))
            {
                continue;
            }

            var args = iface.GetGenericArguments();
            if (args.Length == 2 && args[0] == typeof(string))
            {
                valueType = args[1];
                return true;
            }
        }

        return false;
    }

    private readonly record struct IgnoreBehavior(bool IgnoreAlways, bool IgnoreOnRead, TomlIgnoreCondition? WriteIgnoreCondition);

    private static IgnoreBehavior GetIgnoreBehavior(MemberInfo member)
    {
        var tomlIgnore = member.GetCustomAttribute<TomlIgnoreAttribute>(inherit: true);
        if (tomlIgnore is not null)
        {
            return tomlIgnore.Condition switch
            {
                // An explicit Never overrides DefaultIgnoreCondition, unlike a member without the attribute
                TomlIgnoreCondition.Never => new IgnoreBehavior(IgnoreAlways: false, IgnoreOnRead: false, WriteIgnoreCondition: TomlIgnoreCondition.Never),
                TomlIgnoreCondition.WhenWritingNull => new IgnoreBehavior(IgnoreAlways: false, IgnoreOnRead: false, WriteIgnoreCondition: TomlIgnoreCondition.WhenWritingNull),
                TomlIgnoreCondition.WhenWritingDefault => new IgnoreBehavior(IgnoreAlways: false, IgnoreOnRead: false, WriteIgnoreCondition: TomlIgnoreCondition.WhenWritingDefault),
                TomlIgnoreCondition.WhenWriting => new IgnoreBehavior(IgnoreAlways: false, IgnoreOnRead: false, WriteIgnoreCondition: TomlIgnoreCondition.WhenWriting),
                TomlIgnoreCondition.WhenReading => new IgnoreBehavior(IgnoreAlways: false, IgnoreOnRead: true, WriteIgnoreCondition: null),
                _ => new IgnoreBehavior(IgnoreAlways: true, IgnoreOnRead: false, WriteIgnoreCondition: null),
            };
        }

        return new IgnoreBehavior(IgnoreAlways: false, IgnoreOnRead: false, WriteIgnoreCondition: null);
    }

    // The default value of an enum parameter is stored as its underlying integer, which cannot be passed for a nullable enum
    // An 'in' or 'ref readonly' parameter reads a value of its element type
    private static Type GetParameterValueType(ParameterInfo parameter) => parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;

    private static object? GetParameterDefaultValue(ParameterInfo parameter)
    {
        if (!parameter.HasDefaultValue)
        {
            return null;
        }

        // The metadata stores the constant of an enum or of a native integer as its underlying type, such as Int32 for nint
        var value = parameter.DefaultValue;
        var type = Nullable.GetUnderlyingType(GetParameterValueType(parameter)) ?? GetParameterValueType(parameter);
        if (value is null || value.GetType() == type)
        {
            return value;
        }

        if (type.IsEnum)
        {
            return Enum.ToObject(type, value);
        }

        if (type == typeof(nint))
        {
            return (nint)Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        if (type == typeof(nuint))
        {
            return (nuint)Convert.ToUInt64(value, CultureInfo.InvariantCulture);
        }

        return value;
    }

    private static object? GetDefaultValue(Type type)
    {
        if (!type.IsValueType)
        {
            return null;
        }

        try
        {
            return Activator.CreateInstance(type);
        }
        catch
        {
            return null;
        }
    }

    private static TomlObjectCreationHandling GetObjectCreationHandling(Type type, TomlSerializerOptions options)
    {
        return GetDeclaredObjectCreationHandling(type) ?? options.PreferredObjectCreationHandling;
    }

    private static TomlObjectCreationHandling GetObjectCreationHandling(MemberInfo member, TomlObjectCreationHandling declaringTypeHandling)
    {
        return GetDeclaredObjectCreationHandling(member) ?? declaringTypeHandling;
    }

    private static bool HasExplicitObjectCreationHandling(MemberInfo member)
    {
        return GetDeclaredObjectCreationHandling(member) is not null;
    }

    private static TomlObjectCreationHandling? GetDeclaredObjectCreationHandling(MemberInfo member)
    {
        return member.GetCustomAttribute<TomlObjectCreationHandlingAttribute>(inherit: true)?.Handling;
    }

    private static bool HasSingleOrArrayAttribute(MemberInfo member)
    {
        return member.IsDefined(typeof(TomlSingleOrArrayAttribute), inherit: true);
    }

    private static string? GetSerializedName(MemberInfo member, string defaultName, TomlSerializerOptions options)
    {
        var tomlName = member.GetCustomAttribute<TomlPropertyNameAttribute>(inherit: true);
        if (tomlName is not null)
        {
            return tomlName.Name;
        }

        var namingPolicy = options.PropertyNamingPolicy;
        if (namingPolicy is not null)
        {
            return namingPolicy.ConvertName(defaultName);
        }

        return defaultName;
    }

    private static int GetOrder(MemberInfo member)
    {
        return member.GetCustomAttribute<TomlPropertyOrderAttribute>(inherit: true)?.Order ?? 0;
    }

    // Declaration order, the same as generated code: the members of the base types first, then in each type the
    // fields then the properties, in declaration order (the metadata token)
    private static (int Depth, int Kind, int Token) GetDeclarationOrder(MemberModel m)
    {
        var depth = 0;
        for (var current = m.Member.DeclaringType?.BaseType; current is not null; current = current.BaseType)
        {
            depth++;
        }

        int token;
        try
        {
            token = m.Member.MetadataToken;
        }
        catch (InvalidOperationException)
        {
            token = 0;
        }

        return (depth, m.Member is FieldInfo ? 0 : 1, token);
    }

    private static List<MemberModel> OrderMembers(List<MemberModel> members, TomlMappingOrderPolicy mappingOrder)
    {
        var comparer = StringComparer.Ordinal;

        return mappingOrder switch
        {
            TomlMappingOrderPolicy.Declaration => members.OrderBy(GetDeclarationOrder).ToList(),
            TomlMappingOrderPolicy.Alphabetical => members.OrderBy(m => m.SerializedName, comparer).ToList(),
            TomlMappingOrderPolicy.OrderThenDeclaration => members.OrderBy(m => m.Order).ThenBy(GetDeclarationOrder).ToList(),
            TomlMappingOrderPolicy.OrderThenAlphabetical => members.OrderBy(m => m.Order).ThenBy(m => m.SerializedName, comparer).ToList(),
            _ => members,
        };
    }

    private sealed record MemberModel(
        MemberInfo Member,
        string SerializedName,
        Type MemberType,
        Func<object, object?> Getter,
        Action<object, object?>? Setter,
        int Order,
        TomlIgnoreCondition? WriteIgnoreCondition,
        bool IgnoreOnRead,
        object? DefaultValue,
        TomlObjectCreationHandling ObjectCreationHandling,
        bool HasExplicitObjectCreationHandling,
        bool HasSingleOrArray,
        bool IsRequired,
        bool IsExtensionData,
        TomlPropertyMetadata? FormattingMetadata,
        TomlConverter? Converter,
        bool DisallowNullOnSerialize = false,
        bool DisallowNullOnDeserialize = false,
        PropertyAccessor? Accessor = null);

    // The members or the parameters that were read: a mask for up to 64 of them, like the generated code, and an array for more
    [StructLayout(LayoutKind.Auto)]
    private struct SeenFlags(int count)
    {
        private ulong _mask;

        public readonly bool[]? Array { get; } = count > 64 ? new bool[count] : null;

        public readonly ulong Mask => _mask;

        public bool this[int index]
        {
            readonly get => Array is null ? (_mask & (1UL << index)) != 0 : Array[index];
            set
            {
                if (Array is not null)
                {
                    Array[index] = value;
                }
                else if (value)
                {
                    _mask |= 1UL << index;
                }
                else
                {
                    _mask &= ~(1UL << index);
                }
            }
        }
    }

    private enum AccessorReadResult
    {
        // The metadata is not a TomlTypeInfo<T>: the value is read as an object
        NotTyped,
        Set,
        Recovered,
        Null,
    }

    // The accessors of a property of a class, called through delegates instead of reflection. The typed methods read and
    // write a value type without boxing it.
    [RequiresUnreferencedCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
    [RequiresDynamicCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
    private abstract class PropertyAccessor
    {
        public abstract object? GetValue(object instance);

        // Like PropertyInfo.SetValue: null sets the default value of a value type, and a value of another type is rejected
        public abstract void SetValue(object instance, object? value);

        // Reads the value and sets it. The errors of the value are recovered from like those of the other values. Null is not set
        // when disallowNull is true.
        public abstract AccessorReadResult TryReadAndSet(TomlReader reader, object instance, TomlTypeInfo typeInfo, bool disallowNull);

        // Writes the key and the value of a value type that cannot be null. Returns false, without writing, for another type.
        public abstract bool TryWriteNonNullableValueType(TomlWriter writer, object instance, TomlTypeInfo typeInfo, string serializedName, TomlPropertyMetadata? formattingMetadata, TomlDottedKeyHandling? dottedKeyHandling, HashSet<string>? usedKeys);

        // Null for a property that a delegate cannot call, such as a property of a struct or of a pointer type
        public static PropertyAccessor? TryCreate(Type type, PropertyInfo property, bool hasSetter)
        {
            var propertyType = property.PropertyType;
            if (type.IsValueType || type.ContainsGenericParameters || propertyType.IsPointer || propertyType.IsByRef || propertyType.IsByRefLike || propertyType.IsFunctionPointer || propertyType.ContainsGenericParameters)
            {
                return null;
            }

            try
            {
                var accessorType = typeof(PropertyAccessor<,>).MakeGenericType(type, propertyType);
                var getter = Delegate.CreateDelegate(typeof(Func<,>).MakeGenericType(type, propertyType), property.GetMethod!);
                var setter = hasSetter ? Delegate.CreateDelegate(typeof(Action<,>).MakeGenericType(type, propertyType), property.SetMethod!) : null;
                return (PropertyAccessor)Activator.CreateInstance(accessorType, getter, setter)!;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }

    [RequiresUnreferencedCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
    [RequiresDynamicCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
    private sealed class PropertyAccessor<TDeclaring, TValue>(Func<TDeclaring, TValue> getter, Action<TDeclaring, TValue>? setter) : PropertyAccessor
        where TDeclaring : class
    {
        private static readonly bool IsNonNullableValueType = typeof(TValue).IsValueType && Nullable.GetUnderlyingType(typeof(TValue)) is null;

        // The last metadata of the value: comparing the reference is cheaper than the cast to the generic type
        private TomlTypeInfo<TValue>? _typeInfo;

        public override object? GetValue(object instance) => getter((TDeclaring)instance);

        public override void SetValue(object instance, object? value)
        {
            var typed = value switch
            {
                TValue v => v,
                null => default!,
                _ => throw new ArgumentException($"Object of type '{value.GetType()}' cannot be converted to type '{typeof(TValue)}'.", nameof(value)),
            };

            setter!((TDeclaring)instance, typed);
        }

        public override AccessorReadResult TryReadAndSet(TomlReader reader, object instance, TomlTypeInfo typeInfo, bool disallowNull)
        {
            var typed = _typeInfo;
            if (!ReferenceEquals(typed, typeInfo))
            {
                if (setter is null || typeInfo is not TomlTypeInfo<TValue> newTypeInfo)
                {
                    return AccessorReadResult.NotTyped;
                }

                _typeInfo = typed = newTypeInfo;
            }

            var startState = reader.CurrentState;
            TValue? value;
            try
            {
                value = typed.Read(reader);
            }
            catch (TomlException ex) when (reader.TryRecoverValue(ex, startState))
            {
                return AccessorReadResult.Recovered;
            }

            if (value is null && disallowNull)
            {
                return AccessorReadResult.Null;
            }

            setter!((TDeclaring)instance, value!);
            return AccessorReadResult.Set;
        }

        public override bool TryWriteNonNullableValueType(TomlWriter writer, object instance, TomlTypeInfo typeInfo, string serializedName, TomlPropertyMetadata? formattingMetadata, TomlDottedKeyHandling? dottedKeyHandling, HashSet<string>? usedKeys)
        {
            if (!IsNonNullableValueType || typeInfo is not TomlTypeInfo<TValue> typed)
            {
                return false;
            }

            var value = getter((TDeclaring)instance);
            if (formattingMetadata is not null)
            {
                writer.ApplyPropertyMetadata(serializedName, formattingMetadata);
            }

            writer.WritePropertyName(serializedName, dottedKeyHandling);
            usedKeys?.Add(serializedName);
            typed.Write(writer, value);
            return true;
        }
    }

    // NullabilityInfoContext is disabled in trimmed applications unless the application opts in
    private static NullabilityInfoContext? CreateNullabilityContext(TomlSerializerOptions options)
    {
        if (!options.RespectNullableAnnotations)
        {
            return null;
        }

        if (AppContext.TryGetSwitch("System.Reflection.NullabilityInfoContext.IsSupported", out var isSupported) && !isSupported)
        {
            return null;
        }

        return new NullabilityInfoContext();
    }

    // Value types are handled by their converters; only reference types annotated as non-nullable are enforced
    private static bool DisallowNull(Type type, NullabilityState? state)
    {
        return !type.IsValueType && state == NullabilityState.NotNull;
    }

    private static bool ShouldIgnoreValue(object? memberValue, TomlIgnoreCondition ignoreCondition, object? defaultValue)
    {
        return ignoreCondition switch
        {
            TomlIgnoreCondition.WhenWritingNull => memberValue is null,
            TomlIgnoreCondition.WhenWritingDefault => memberValue is null || (defaultValue is not null && Equals(memberValue, defaultValue)),
            TomlIgnoreCondition.WhenWriting => true,
            _ => false,
        };
    }

    [RequiresUnreferencedCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
    [RequiresDynamicCode("Reflection-based TOML serialization is not compatible with trimming/NativeAOT. Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.")]
    private sealed class ReflectionObjectTomlTypeInfo : TomlTypeInfo
    {
        private const int MaxStackallocPropertyNameLength = 128;

        private readonly List<MemberModel> _members;
        private readonly Dictionary<string, int> _indexByName;
        private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _indexByNameLookup;

        // The names of the members, as the last document wrote them when they are case-insensitive: the keys of a table are usually in the
        // order of the members, so each one is compared with the name of the member after the last one found before it is searched. The
        // threads that read a value at the same time share the names, which only makes the hints less useful: a name is always compared
        // before its member is used.
        private readonly ExpectedName?[] _expectedNames;
        private TomlTypeInfo?[]? _memberTypeInfos;
        private readonly ConstructorInfo? _constructor;
        private ConstructorInvoker? _constructorInvoker;
        private readonly string? _constructorError;
        private readonly ParameterBinding[] _parameters;

        // Like System.Text.Json, a member bound to a constructor parameter gets its value from the constructor only, so the
        // constructor can validate or normalize it
        private readonly bool[] _memberBoundToConstructor = [];
        private readonly Dictionary<string, int>? _parameterIndexByName;
        private readonly bool _hasRequiredMembers;
        private readonly int _extensionDataIndex;
        private readonly Type? _extensionDataValueType;
        private readonly ExtensionDataAccessor? _extensionDataAccessor;
        private readonly StringComparer _nameComparer;
        private readonly bool _invokeOnSerializing;
        private readonly bool _invokeOnSerialized;
        private readonly bool _invokeOnDeserializing;
        private readonly bool _invokeOnDeserialized;
        private readonly TomlDottedKeyHandling? _dottedKeyHandling;
        private readonly TomlUnmappedMemberHandling _unmappedMemberHandling;

        public ReflectionObjectTomlTypeInfo(Type type, TomlSerializerOptions options, List<MemberModel> members, ConstructorInfo? constructor, string? constructorError, TomlDottedKeyHandling? dottedKeyHandling)
            : base(type, options)
        {
            _members = members ?? throw new ArgumentNullException(nameof(members));
            _constructor = constructor;
            _constructorError = constructorError;
            _dottedKeyHandling = dottedKeyHandling;
            _unmappedMemberHandling = GetUnmappedMemberHandling(type, options);
            _nameComparer = options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            _invokeOnSerializing = typeof(ITomlOnSerializing).IsAssignableFrom(type);
            _invokeOnSerialized = typeof(ITomlOnSerialized).IsAssignableFrom(type);
            _invokeOnDeserializing = typeof(ITomlOnDeserializing).IsAssignableFrom(type);
            _invokeOnDeserialized = typeof(ITomlOnDeserialized).IsAssignableFrom(type);
            _indexByName = new Dictionary<string, int>(
                _members.Count,
                _nameComparer);
            _indexByNameLookup = _indexByName.GetAlternateLookup<ReadOnlySpan<char>>();
            _expectedNames = new ExpectedName?[_members.Count];

            _extensionDataIndex = -1;
            _extensionDataValueType = null;
            for (var i = 0; i < _members.Count; i++)
            {
                if (!_members[i].IsExtensionData)
                {
                    continue;
                }

                if (_extensionDataIndex != -1)
                {
                    throw TomlException.CreateConfigurationError($"Multiple extension data members are not supported on type '{type.FullName}'.");
                }

                if (!TryGetExtensionDataValueType(_members[i].MemberType, out var valueType))
                {
                    throw TomlException.CreateConfigurationError($"Extension data member '{_members[i].Member.Name}' on '{type.FullName}' must be a dictionary-like type with string keys.");
                }

                _extensionDataIndex = i;
                _extensionDataValueType = valueType;
                _extensionDataAccessor = (ExtensionDataAccessor)Activator.CreateInstance(typeof(ExtensionDataAccessor<>).MakeGenericType(valueType))!;
            }

            for (var i = 0; i < _members.Count; i++)
            {
                var name = _members[i].SerializedName;
                if (_members[i].IsExtensionData)
                {
                    continue;
                }

                // Reading would fill only one of them, and writing would write the key twice
                if (!_indexByName.TryAdd(name, i))
                {
                    throw TomlException.CreateConfigurationError($"The TOML key '{name}' is used by the members '{_members[_indexByName[name]].Member.Name}' and '{_members[i].Member.Name}' of '{type.FullName}'.");
                }

                _expectedNames[i] = new ExpectedName(name);
            }

            _hasRequiredMembers = false;
            for (var i = 0; i < _members.Count; i++)
            {
                if (_members[i].IsRequired && !_members[i].IgnoreOnRead && !_members[i].IsExtensionData)
                {
                    _hasRequiredMembers = true;
                    break;
                }
            }

            if (_constructor is null)
            {
                _parameters = Array.Empty<ParameterBinding>();
                _parameterIndexByName = null;
                return;
            }

            var ctorParameters = _constructor.GetParameters();
            if (ctorParameters.Length == 0)
            {
                _parameters = Array.Empty<ParameterBinding>();
                _parameterIndexByName = null;
                return;
            }

            _parameters = new ParameterBinding[ctorParameters.Length];
            _memberBoundToConstructor = new bool[_members.Count];
            var nullabilityContext = CreateNullabilityContext(options);
            _parameterIndexByName = new Dictionary<string, int>(
                ctorParameters.Length,
                options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

            for (var i = 0; i < ctorParameters.Length; i++)
            {
                var parameter = ctorParameters[i];
                var parameterName = parameter.Name;
                if (string.IsNullOrEmpty(parameterName))
                {
                    var fallback = $"arg{i}";
                    _parameterIndexByName.Add(fallback, i);
                    _parameters[i] = new ParameterBinding(fallback, GetParameterValueType(parameter), parameter.HasDefaultValue, GetParameterDefaultValue(parameter), MemberIndex: null, fallback, DisallowNull(GetParameterValueType(parameter), nullabilityContext?.Create(parameter).WriteState));
                    continue;
                }

                var memberIndex = FindMemberIndexByClrName(parameterName);
                var keyName = memberIndex >= 0
                    ? _members[memberIndex].SerializedName
                    : options.PropertyNamingPolicy?.ConvertName(parameterName) ?? parameterName;

                if (_parameterIndexByName.ContainsKey(keyName))
                {
                    throw TomlException.CreateConfigurationError($"Constructor parameter name collision for key '{keyName}' on type '{type.FullName}'.");
                }

                _parameterIndexByName.Add(keyName, i);
                _parameters[i] = new ParameterBinding(keyName, GetParameterValueType(parameter), parameter.HasDefaultValue, GetParameterDefaultValue(parameter), memberIndex >= 0 ? memberIndex : null, parameterName, DisallowNull(GetParameterValueType(parameter), nullabilityContext?.Create(parameter).WriteState));
                if (memberIndex >= 0)
                {
                    _memberBoundToConstructor[memberIndex] = true;
                }
            }
        }

        public override bool WritesTable => true;

        // [TomlUnmappedMemberHandling] takes precedence over the options
        private static TomlUnmappedMemberHandling GetUnmappedMemberHandling(Type type, TomlSerializerOptions options)
        {
            return type.GetCustomAttribute<TomlUnmappedMemberHandlingAttribute>(inherit: false)?.Handling ?? options.UnmappedMemberHandling;
        }

        private void SkipUnmappedMember(TomlReader reader, string name)
        {
            // Like a missing required key, the key is reported with the other errors of the table
            if (_unmappedMemberHandling == TomlUnmappedMemberHandling.Disallow)
            {
                reader.OperationState.RecordOrThrow(reader.CreateException($"The TOML key '{name}' could not be mapped to '{Type.FullName}'."));
            }

            reader.Skip();
        }

        private TomlException CreateNullForNonNullableMemberException(TomlReader reader, string name)
        {
            return reader.CreateException($"The TOML key '{name}' cannot be null because '{Type.FullName}' declares it as non-nullable.");
        }

        public override void Write(TomlWriter writer, object? value)
        {
            ArgumentNullException.ThrowIfNull(writer);

            if (value is null)
            {
                throw new TomlException("TOML does not support null values.");
            }

            if (_invokeOnSerializing)
            {
                ((ITomlOnSerializing)value).OnTomlSerializing();
            }

            writer.WriteStartTable(_members.Count);
            writer.TryAttachMetadata(value);
            HashSet<string>? usedKeys = null;
            if (_extensionDataIndex != -1)
            {
                usedKeys = new HashSet<string>(_nameComparer);
            }

            for (var i = 0; i < _members.Count; i++)
            {
                var member = _members[i];
                if (member.IsExtensionData || member.WriteIgnoreCondition == TomlIgnoreCondition.WhenWriting)
                {
                    continue;
                }

                // A value type that cannot be null is never skipped by these conditions: it is written without boxing it
                var ignoreCondition = member.WriteIgnoreCondition ?? Options.DefaultIgnoreCondition;
                if (member.Accessor is { } accessor && member.Converter is null && ignoreCondition is TomlIgnoreCondition.Never or TomlIgnoreCondition.WhenWritingNull &&
                    accessor.TryWriteNonNullableValueType(writer, value, GetMemberTypeInfo(writer.OperationState, i, member.MemberType), member.SerializedName, member.FormattingMetadata, _dottedKeyHandling, usedKeys))
                {
                    continue;
                }

                // The check applies before DefaultIgnoreCondition, but a member whose own ignore condition skips null values is
                // skipped
                var memberValue = member.Getter(value);
                if (memberValue is null && member.DisallowNullOnSerialize && member.WriteIgnoreCondition is not (TomlIgnoreCondition.WhenWritingNull or TomlIgnoreCondition.WhenWritingDefault))
                {
                    throw new TomlException($"The member '{member.Member.Name}' on '{Type.FullName}' cannot be serialized as null because it is declared as non-nullable.");
                }

                if (ShouldIgnoreValue(memberValue, ignoreCondition, member.DefaultValue))
                {
                    continue;
                }

                if (memberValue is null)
                {
                    throw new TomlException($"The member '{member.Member.Name}' on '{Type.FullName}' is null, which TOML cannot represent. Use {nameof(TomlIgnoreCondition)}.{nameof(TomlIgnoreCondition.WhenWritingNull)} to skip it.");
                }

                if (member.FormattingMetadata is not null)
                {
                    writer.ApplyPropertyMetadata(member.SerializedName, member.FormattingMetadata);
                }

                writer.WritePropertyName(member.SerializedName, _dottedKeyHandling);
                usedKeys?.Add(member.SerializedName);
                if (member.Converter is { } converter)
                {
                    converter.Write(writer, memberValue);
                }
                else
                {
                    var typeInfo = GetMemberTypeInfo(writer.OperationState, i, member.MemberType);
                    typeInfo.Write(writer, memberValue);
                }
            }

            if (_extensionDataIndex != -1)
            {
                var extensionMember = _members[_extensionDataIndex];
                var extensionDictionary = extensionMember.Getter(value);
                if (extensionDictionary is not null)
                {
                    foreach (var entry in EnumerateExtensionData(extensionDictionary))
                    {
                        // Extension data holds the keys of the document, which are written back as they were read, like
                        // System.Text.Json: DictionaryKeyPolicy does not apply, and a key such as "a.b" is not expanded
                        var key = entry.Key;
                        if (usedKeys is not null && usedKeys.Contains(key))
                        {
                            throw new TomlException($"Extension data key '{key}' conflicts with an existing member key.");
                        }

                        writer.WritePropertyNameLiteral(key);
                        if (_extensionDataValueType == typeof(object))
                        {
                            TomlUntypedObjectConverter.Instance.Write(writer, entry.Value);
                        }
                        else
                        {
                            var typeInfo = writer.ResolveTypeInfo(_extensionDataValueType!);
                            typeInfo.Write(writer, entry.Value);
                        }
                    }
                }
            }

            writer.WriteEndTable();

            if (_invokeOnSerialized)
            {
                ((ITomlOnSerialized)value).OnTomlSerialized();
            }
        }

        public override object? ReadAsObject(TomlReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);

            if (reader.TokenType != TomlTokenType.StartTable)
            {
                throw reader.CreateException($"Expected {TomlTokenType.StartTable} token but was {reader.TokenType}.");
            }

            if (_constructorError is not null)
            {
                throw TomlException.CreateConfigurationError(_constructorError);
            }

            var tableStart = reader.CurrentState;

            if (_parameters.Length > 0)
            {
                return ReadWithConstructor(reader, tableStart);
            }

            var instance = CreateInstance(tableStart);
            return ReadIntoExistingInstance(reader, instance, tableStart, invokeDeserializingCallback: true);
        }

        public override object? ReadInto(TomlReader reader, object? existingValue)
        {
            ArgumentNullException.ThrowIfNull(reader);

            if (existingValue is null || !Type.IsInstanceOfType(existingValue))
            {
                return base.ReadInto(reader, existingValue);
            }

            if (reader.TokenType != TomlTokenType.StartTable)
            {
                throw reader.CreateException($"Expected {TomlTokenType.StartTable} token but was {reader.TokenType}.");
            }

            return ReadIntoExistingInstance(reader, existingValue, reader.CurrentState, invokeDeserializingCallback: true);
        }

        private object ReadIntoExistingInstance(TomlReader reader, object instance, TomlReaderState tableStart, bool invokeDeserializingCallback)
        {
            // Like generated code, a table whose values have errors is not used: its callback does not run
            var diagnosticCount = reader.OperationState.DiagnosticCount;
            if (invokeDeserializingCallback && _invokeOnDeserializing)
            {
                ((ITomlOnDeserializing)instance).OnTomlDeserializing();
            }

            TomlPropertiesMetadata? propertiesMetadata = null;
            if (Options.MetadataStore is not null && !Type.IsValueType)
            {
                propertiesMetadata = new TomlPropertiesMetadata();
            }

            var needsSeen = Options.DuplicateKeyHandling == TomlDuplicateKeyHandling.Error || _hasRequiredMembers;
            // A mask for a type of up to 64 members, like the generated code, and an array for a larger one
            var useSeenMask = _members.Count <= 64;
            ulong seenMask = 0;
            var seen = needsSeen && !useSeenMask ? new bool[_members.Count] : null;

            string? inlineValueName = null;
            string? lastPropertyName = null;
            var expectedMember = 0;
            reader.Read(); // first property or end
            while (true)
            {
                // The trailing comment of an inline array or table follows its closing token, the token before this one
                if (inlineValueName is not null)
                {
                    TomlPropertyMetadataCapture.AppendTrailingTrivia(propertiesMetadata, inlineValueName, reader.PreviousTrailingTrivia);
                    inlineValueName = null;
                }

                if (reader.TokenType == TomlTokenType.EndTable)
                {
                    break;
                }

                if (reader.TokenType != TomlTokenType.PropertyName)
                {
                    throw reader.CreateException($"Expected {TomlTokenType.PropertyName} token but was {reader.TokenType}.");
                }

                // The location and the comments are only computed for the metadata store
                var leadingTrivia = propertiesMetadata is not null ? reader.CurrentLeadingTrivia : null;
                var nameSpan = propertiesMetadata is not null ? reader.CurrentSpan : null;
                var memberIndex = FindMember(reader, ref expectedMember, out var name);
                reader.Read(); // value
                if (propertiesMetadata is not null)
                {
                    TomlPropertyMetadataCapture.Capture(propertiesMetadata, name, nameSpan, leadingTrivia, reader.CurrentTrailingTrivia, TomlPropertyMetadataCapture.GetDisplayKind(reader));
                    lastPropertyName = name;
                    if (reader.IsInlineContainer)
                    {
                        inlineValueName = name;
                    }
                }

                if (memberIndex >= 0)
                {
                    var member = _members[memberIndex];
                    if (member.IgnoreOnRead)
                    {
                        reader.Skip();
                        continue;
                    }

                    // seen also tracks the required members, so it can exist when duplicate keys are allowed
                    if (needsSeen && (useSeenMask ? (seenMask & (1UL << memberIndex)) != 0 : seen![memberIndex]) && Options.DuplicateKeyHandling == TomlDuplicateKeyHandling.Error)
                    {
                        // The errors of the table that extends the member are recovered from like those of any value
                        var extensionStartState = reader.CurrentState;
                        bool extended;
                        try
                        {
                            extended = TryReadTableHeaderExtension(reader, instance, member);
                        }
                        catch (TomlException ex) when (reader.TryRecoverValue(ex, extensionStartState))
                        {
                            continue;
                        }

                        if (extended)
                        {
                            continue;
                        }

                        reader.ReportDuplicateKey(name);
                        continue;
                    }

                    if (useSeenMask)
                    {
                        seenMask |= 1UL << memberIndex;
                    }
                    else if (seen is not null)
                    {
                        seen[memberIndex] = true;
                    }

                    if (member.Setter is null && member.ObjectCreationHandling != TomlObjectCreationHandling.Populate && !member.HasSingleOrArray)
                    {
                        reader.Skip();
                        continue;
                    }

                    // A property of a class is read and set without boxing its value
                    if (member.Accessor is { } accessor && member.Setter is not null && member.Converter is null && !member.HasSingleOrArray && member.ObjectCreationHandling != TomlObjectCreationHandling.Populate)
                    {
                        var typeInfo = GetMemberTypeInfo(reader.OperationState, memberIndex, member.MemberType);
                        switch (accessor.TryReadAndSet(reader, instance, typeInfo, member.DisallowNullOnDeserialize))
                        {
                            case AccessorReadResult.Set:
                            case AccessorReadResult.Recovered:
                                continue;
                            case AccessorReadResult.Null:
                                throw CreateNullForNonNullableMemberException(reader, name);
                        }
                    }

                    var memberValueStartState = reader.CurrentState;
                    object? memberValue;
                    try
                    {
                        memberValue = ReadMemberValue(reader, instance, member, memberIndex);
                    }
                    catch (TomlException ex) when (reader.TryRecoverValue(ex, memberValueStartState))
                    {
                        continue;
                    }

                    if (memberValue is null && member.DisallowNullOnDeserialize)
                    {
                        throw CreateNullForNonNullableMemberException(reader, name);
                    }

                    if (member.Setter is not null)
                    {
                        member.Setter(instance, memberValue);
                    }

                    continue;
                }

                if (_extensionDataIndex != -1)
                {
                    var extensionDictionary = EnsureExtensionDataDictionary(instance);
                    var extensionValueStartState = reader.CurrentState;
                    object? extensionValue;
                    try
                    {
                        extensionValue = ReadExtensionValue(reader);
                    }
                    catch (TomlException ex) when (reader.TryRecoverValue(ex, extensionValueStartState))
                    {
                        continue;
                    }

                    SetExtensionData(extensionDictionary, name, extensionValue);
                    continue;
                }

                SkipUnmappedMember(reader, name);
            }

            var tableEnd = reader.CurrentState;
            TomlPropertyMetadataCapture.AppendTrailingTriviaAfterEndOfLine(propertiesMetadata, lastPropertyName, reader.CurrentLeadingTrivia);
            reader.Read(); // consume EndTable

            if (_hasRequiredMembers)
            {
                ValidateRequiredMembers(reader, seen, seenMask, tableStart, tableEnd);
            }

            reader.OperationState.ThrowIfDiagnosticsSince(diagnosticCount, tableStart);

            if (propertiesMetadata is not null)
            {
                Options.MetadataStore!.SetProperties(instance, propertiesMetadata);
            }

            if (_invokeOnDeserialized)
            {
                ((ITomlOnDeserialized)instance).OnTomlDeserialized();
            }

            return instance;
        }

        private object? ReadMemberValue(TomlReader reader, object instance, MemberModel member, int memberIndex)
        {
            if (member.HasSingleOrArray)
            {
                return ReadSingleOrArrayMemberValue(reader, instance, member);
            }

            if (member.ObjectCreationHandling != TomlObjectCreationHandling.Populate)
            {
                return member.Converter is { } converter
                    ? ReadWithConverter(reader, converter, member.MemberType)
                    : GetMemberTypeInfo(reader.OperationState, memberIndex, member.MemberType).ReadAsObject(reader);
            }

            var existingValue = member.Getter(instance);
            return ReadMemberValueWithPopulate(reader, member, existingValue);
        }

        // The metadata of the type of a member, resolved once for the options of this metadata: an operation with other options
        // resolves it with its own
        private TomlTypeInfo GetMemberTypeInfo(TomlSerializationOperationState operationState, int memberIndex, Type memberType)
        {
            if (!ReferenceEquals(operationState.Options, Options))
            {
                return operationState.ResolveTypeInfo(memberType);
            }

            var typeInfos = _memberTypeInfos ??= new TomlTypeInfo?[_members.Count];
            return typeInfos[memberIndex] ??= operationState.ResolveTypeInfo(memberType);
        }

        private static object? ReadMemberValue(TomlReader reader, MemberModel member)
        {
            if (member.Converter is { } converter)
            {
                return ReadWithConverter(reader, converter, member.MemberType);
            }

            var typeInfo = reader.ResolveTypeInfo(member.MemberType);
            return typeInfo.ReadAsObject(reader);
        }

        private object? ReadMemberValueWithPopulate(TomlReader reader, MemberModel member, object? existingValue)
        {
            if (member.MemberType.IsValueType && member.Setter is null)
            {
                if (member.HasExplicitObjectCreationHandling)
                {
                    throw TomlException.CreateConfigurationError(
                        $"Member '{member.Member.Name}' on '{Type.FullName}' uses {nameof(TomlObjectCreationHandling)}.{nameof(TomlObjectCreationHandling.Populate)} but requires a setter because '{member.MemberType.FullName}' is a value type.");
                }

                reader.Skip();
                return existingValue;
            }

            if (existingValue is null)
            {
                if (member.Setter is null)
                {
                    reader.Skip();
                    return null;
                }

                return ReflectionObjectTomlTypeInfo.ReadMemberValue(reader, member);
            }

            object? populatedValue;
            if (member.Converter is { } converter)
            {
                populatedValue = ReadWithConverter(reader, converter, member.MemberType);
            }
            else
            {
                var typeInfo = reader.ResolveTypeInfo(member.MemberType);
                populatedValue = typeInfo.ReadInto(reader, existingValue);
            }

            if (member.Setter is null)
            {
                if (!ReferenceEquals(existingValue, populatedValue))
                {
                    if (member.HasExplicitObjectCreationHandling)
                    {
                        throw TomlException.CreateConfigurationError(
                            $"Member '{member.Member.Name}' on '{Type.FullName}' uses {nameof(TomlObjectCreationHandling)}.{nameof(TomlObjectCreationHandling.Populate)} but '{member.MemberType.FullName}' doesn't support populating.");
                    }

                    return existingValue;
                }

                return existingValue;
            }

            return populatedValue;
        }

        private object? ReadSingleOrArrayMemberValue(TomlReader reader, object instance, MemberModel member)
        {
            var existingValue = member.Getter(instance);
            var shouldPopulateExisting = existingValue is not null && (member.Setter is null || member.ObjectCreationHandling == TomlObjectCreationHandling.Populate);

            if (reader.TokenType == TomlTokenType.StartArray)
            {
                if (!shouldPopulateExisting)
                {
                    // Like a single value, an array cannot be stored in a get-only member without a collection
                    if (member.Setter is null)
                    {
                        throw TomlException.CreateConfigurationError(
                            $"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but the existing collection is null or cannot be populated.");
                    }

                    return ReflectionObjectTomlTypeInfo.ReadMemberValue(reader, member);
                }

                if (!reader.OperationState.SingleOrArrayCollections.CanPopulate(member.MemberType, existingValue!))
                {
                    if (member.Setter is null)
                    {
                        throw TomlException.CreateConfigurationError(
                            $"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but '{member.MemberType.FullName}' doesn't support populating the existing collection.");
                    }

                    return ReflectionObjectTomlTypeInfo.ReadMemberValue(reader, member);
                }

                if (member.Converter is { } converter)
                {
                    return ReadWithConverter(reader, converter, member.MemberType);
                }

                var typeInfo = reader.ResolveTypeInfo(member.MemberType);
                var populatedValue = typeInfo.ReadInto(reader, existingValue);
                if (member.Setter is null && !ReferenceEquals(existingValue, populatedValue))
                {
                    throw TomlException.CreateConfigurationError(
                        $"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but '{member.MemberType.FullName}' doesn't support populating the existing collection.");
                }

                return populatedValue;
            }

            if (!reader.OperationState.SingleOrArrayCollections.IsSupported(member.MemberType))
            {
                throw TomlException.CreateConfigurationError(
                    $"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but '{member.MemberType.FullName}' is not a supported collection type.");
            }

            if (shouldPopulateExisting)
            {
                if (!reader.OperationState.SingleOrArrayCollections.CanPopulate(member.MemberType, existingValue!))
                {
                    if (member.Setter is null)
                    {
                        throw TomlException.CreateConfigurationError(
                            $"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but '{member.MemberType.FullName}' doesn't support populating the existing collection.");
                    }

                    return reader.OperationState.SingleOrArrayCollections.ReadSingleElementAsCollection(reader, member.MemberType);
                }

                return reader.OperationState.SingleOrArrayCollections.ReadSingleElementIntoExisting(reader, member.MemberType, existingValue!);
            }

            if (member.Setter is null)
            {
                throw TomlException.CreateConfigurationError(
                    $"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but the existing collection is null or cannot be populated.");
            }

            return reader.OperationState.SingleOrArrayCollections.ReadSingleElementAsCollection(reader, member.MemberType);
        }

        // The location of the table is only computed for the error
        private object CreateInstance(TomlReaderState tableStart)
        {
            try
            {
                if (_constructor is not null && _parameters.Length == 0)
                {
                    var invoker = _constructorInvoker ??= ConstructorInvoker.Create(_constructor);
                    return invoker.Invoke();
                }

                return Activator.CreateInstance(Type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DoNotWrapExceptions, binder: null, args: null, culture: null)!;
            }
            catch (Exception ex)
            {
                throw CreateInstanceException(tableStart.Span, ex);
            }
        }

        private TomlException CreateInstanceException(TomlSourceSpan? span, Exception innerException)
        {
            var message = $"Failed to create an instance of '{Type.FullName}'.";
            return span is { } value ? new TomlException(value, message, innerException) : new TomlException(message, innerException);
        }

        // An extension data member is a non-generic IDictionary (Dictionary<string, T>) or an IDictionary<string, object>
        // (TomlTable)
        private bool IsExtensionDataDictionary(object? value) => _extensionDataAccessor!.IsDictionary(value);

        private void SetExtensionData(object dictionary, string key, object? value) => _extensionDataAccessor!.Set(dictionary, key, value);

        private IEnumerable<KeyValuePair<string, object?>> EnumerateExtensionData(object dictionary) => _extensionDataAccessor!.Enumerate(dictionary);

        // The extension data member can be any IDictionary<string, TValue>, like in generated code, not only a non-generic
        // dictionary or an IDictionary<string, object>
        private abstract class ExtensionDataAccessor
        {
            public abstract bool IsDictionary(object? value);

            public abstract void Set(object dictionary, string key, object? value);

            public abstract IEnumerable<KeyValuePair<string, object?>> Enumerate(object dictionary);
        }

        private sealed class ExtensionDataAccessor<TValue> : ExtensionDataAccessor
        {
            public override bool IsDictionary(object? value) => value is IDictionary or IDictionary<string, TValue>;

            public override void Set(object dictionary, string key, object? value)
            {
                if (dictionary is IDictionary<string, TValue> genericDictionary)
                {
                    genericDictionary[key] = (TValue)value!;
                }
                else
                {
                    ((IDictionary)dictionary)[key] = value;
                }
            }

            public override IEnumerable<KeyValuePair<string, object?>> Enumerate(object dictionary)
            {
                if (dictionary is IDictionary<string, TValue> genericDictionary)
                {
                    foreach (var entry in genericDictionary)
                    {
                        yield return new KeyValuePair<string, object?>(entry.Key, entry.Value);
                    }

                    yield break;
                }

                foreach (DictionaryEntry entry in (IDictionary)dictionary)
                {
                    if (entry.Key is not string key)
                    {
                        throw new TomlException($"Extension data keys must be strings but encountered '{entry.Key?.GetType().FullName}'.");
                    }

                    yield return new KeyValuePair<string, object?>(key, entry.Value);
                }
            }
        }

        private object EnsureExtensionDataDictionary(object instance)
        {
            if (_extensionDataIndex == -1)
            {
                throw new InvalidOperationException("No extension data member is configured.");
            }

            var extensionMember = _members[_extensionDataIndex];
            var existing = extensionMember.Getter(instance);
            if (IsExtensionDataDictionary(existing))
            {
                return existing!;
            }

            if (existing is null)
            {
                if (extensionMember.Setter is null)
                {
                    throw TomlException.CreateConfigurationError($"Extension data member '{extensionMember.Member.Name}' is null and cannot be initialized.");
                }

                var created = CreateExtensionDataDictionary(extensionMember.MemberType);
                extensionMember.Setter(instance, created);
                return created;
            }

            throw TomlException.CreateConfigurationError($"Extension data member '{extensionMember.Member.Name}' must be a dictionary-like type.");
        }

        private object CreateExtensionDataDictionary(Type memberType)
        {
            if (!memberType.IsInterface && !memberType.IsAbstract)
            {
                try
                {
                    var created = Activator.CreateInstance(memberType);
                    if (IsExtensionDataDictionary(created))
                    {
                        return created!;
                    }
                }
                catch
                {
                }
            }

            var valueType = _extensionDataValueType ?? typeof(object);
            var fallbackType = typeof(Dictionary<,>).MakeGenericType(typeof(string), valueType);
            return (IDictionary)Activator.CreateInstance(fallbackType)!;
        }

        private object? ReadExtensionValue(TomlReader reader)
        {
            if (_extensionDataValueType == typeof(object))
            {
                return TomlUntypedObjectConverter.ReadValue(reader);
            }

            var typeInfo = reader.ResolveTypeInfo(_extensionDataValueType!);
            return typeInfo.ReadAsObject(reader);
        }

        private object ReadWithConstructor(TomlReader reader, TomlReaderState tableStart)
        {
            var diagnosticCount = reader.OperationState.DiagnosticCount;
            TomlPropertiesMetadata? propertiesMetadata = null;
            if (Options.MetadataStore is not null && !Type.IsValueType)
            {
                propertiesMetadata = new TomlPropertiesMetadata();
            }

            // The arguments are in a pooled array: the constructor invoker takes a span of them
            var ctorArgs = ArrayPool<object?>.Shared.Rent(_parameters.Length);
            Array.Clear(ctorArgs, 0, _parameters.Length);
            var ctorSeen = new SeenFlags(_parameters.Length);

            // The values of the members that are not bound to a parameter, set once the instance is created: a record has none
            object?[]? memberValues = null;
            var memberSeen = new SeenFlags(_members.Count);
            Dictionary<string, object?>? extensionData = null;

            string? inlineValueName = null;
            string? lastPropertyName = null;
            var expectedMember = 0;
            reader.Read(); // first property or end
            while (true)
            {
                // The trailing comment of an inline array or table follows its closing token, the token before this one
                if (inlineValueName is not null)
                {
                    TomlPropertyMetadataCapture.AppendTrailingTrivia(propertiesMetadata, inlineValueName, reader.PreviousTrailingTrivia);
                    inlineValueName = null;
                }

                if (reader.TokenType == TomlTokenType.EndTable)
                {
                    break;
                }

                if (reader.TokenType != TomlTokenType.PropertyName)
                {
                    throw reader.CreateException($"Expected {TomlTokenType.PropertyName} token but was {reader.TokenType}.");
                }

                // The location and the comments are only computed for the metadata store
                var leadingTrivia = propertiesMetadata is not null ? reader.CurrentLeadingTrivia : null;
                var nameSpan = propertiesMetadata is not null ? reader.CurrentSpan : null;
                var foundMemberIndex = FindMember(reader, ref expectedMember, out var name);
                reader.Read(); // value
                if (propertiesMetadata is not null)
                {
                    TomlPropertyMetadataCapture.Capture(propertiesMetadata, name, nameSpan, leadingTrivia, reader.CurrentTrailingTrivia, TomlPropertyMetadataCapture.GetDisplayKind(reader));
                    lastPropertyName = name;
                    if (reader.IsInlineContainer)
                    {
                        inlineValueName = name;
                    }
                }

                if (foundMemberIndex >= 0 && _members[foundMemberIndex].IgnoreOnRead)
                {
                    reader.Skip();
                    continue;
                }

                if (_parameterIndexByName is not null && _parameterIndexByName.TryGetValue(name, out var parameterIndex))
                {
                    if (ctorSeen[parameterIndex] && Options.DuplicateKeyHandling == TomlDuplicateKeyHandling.Error)
                    {
                        var duplicateBinding = _parameters[parameterIndex];
                        var extensionStartState = reader.CurrentState;
                        bool extended;
                        object? updatedArgument;
                        try
                        {
                            extended = ReflectionObjectTomlTypeInfo.TryReadTableHeaderExtension(reader, ctorArgs, parameterIndex, duplicateBinding.ParameterType, out updatedArgument);
                        }
                        catch (TomlException ex) when (reader.TryRecoverValue(ex, extensionStartState))
                        {
                            continue;
                        }

                        if (extended)
                        {
                            ctorArgs[parameterIndex] = updatedArgument;
                            if (duplicateBinding.MemberIndex is { } duplicateLinkedMemberIndex && duplicateLinkedMemberIndex >= 0 && duplicateLinkedMemberIndex < _members.Count)
                            {
                                memberSeen[duplicateLinkedMemberIndex] = true;
                                (memberValues ??= new object?[_members.Count])[duplicateLinkedMemberIndex] = updatedArgument;
                            }

                            continue;
                        }

                        reader.ReportDuplicateKey(name);
                        continue;
                    }

                    ctorSeen[parameterIndex] = true;
                    var binding = _parameters[parameterIndex];

                    var valueStartState = reader.CurrentState;
                    object? value;
                    try
                    {
                        MemberModel? linkedMember = binding.MemberIndex is { } linkedIndex && linkedIndex >= 0 && linkedIndex < _members.Count ? _members[linkedIndex] : null;
                        if (linkedMember?.Converter is { } converter)
                        {
                            value = ReadWithConverter(reader, converter, binding.ParameterType);
                        }
                        else if (linkedMember is { HasSingleOrArray: true } && reader.TokenType != TomlTokenType.StartArray)
                        {
                            // Like the member, the parameter of a [TomlSingleOrArray] member reads a single value as a collection
                            value = reader.OperationState.SingleOrArrayCollections.ReadSingleElementAsCollection(reader, binding.ParameterType);
                        }
                        else
                        {
                            var typeInfo = reader.ResolveTypeInfo(binding.ParameterType);
                            value = typeInfo.ReadAsObject(reader);
                        }
                    }
                    catch (TomlException ex) when (reader.TryRecoverValue(ex, valueStartState))
                    {
                        continue;
                    }

                    if (value is null && binding.DisallowNull)
                    {
                        throw reader.CreateException($"The constructor parameter '{binding.ParameterName ?? binding.KeyName}' on '{Type.FullName}' cannot be null because it is declared as non-nullable.");
                    }

                    ctorArgs[parameterIndex] = value;

                    if (binding.MemberIndex is { } linkedMemberIndex && linkedMemberIndex >= 0 && linkedMemberIndex < _members.Count)
                    {
                        memberSeen[linkedMemberIndex] = true;
                    }

                    continue;
                }

                if (foundMemberIndex >= 0)
                {
                    var memberIndex = foundMemberIndex;
                    if (memberSeen[memberIndex] && Options.DuplicateKeyHandling == TomlDuplicateKeyHandling.Error)
                    {
                        var duplicateMember = _members[memberIndex];
                        var extensionStartState = reader.CurrentState;
                        bool extended;
                        try
                        {
                            extended = ReflectionObjectTomlTypeInfo.TryReadTableHeaderExtension(reader, memberValues ??= new object?[_members.Count], memberIndex, duplicateMember);
                        }
                        catch (TomlException ex) when (reader.TryRecoverValue(ex, extensionStartState))
                        {
                            continue;
                        }

                        if (extended)
                        {
                            continue;
                        }

                        reader.ReportDuplicateKey(name);
                        continue;
                    }

                    memberSeen[memberIndex] = true;
                    var member = _members[memberIndex];

                    if (member.Setter is null && !member.HasSingleOrArray)
                    {
                        // The instance is created after the members are read, so the value would be lost
                        if (member.HasExplicitObjectCreationHandling && member.ObjectCreationHandling == TomlObjectCreationHandling.Populate)
                        {
                            throw TomlException.CreateConfigurationError($"Member '{member.Member.Name}' on '{Type.FullName}' uses {nameof(TomlObjectCreationHandling)}.{nameof(TomlObjectCreationHandling.Populate)} but cannot be populated because '{Type.FullName}' is created with a constructor that has parameters.");
                        }

                        reader.Skip();
                        continue;
                    }

                    var valueStartState = reader.CurrentState;
                    object? value;
                    try
                    {
                        if (member.HasSingleOrArray && reader.TokenType != TomlTokenType.StartArray)
                        {
                            value = reader.OperationState.SingleOrArrayCollections.ReadSingleElementAsCollection(reader, member.MemberType);
                        }
                        else if (member.Converter is { } converter)
                        {
                            value = ReadWithConverter(reader, converter, member.MemberType);
                        }
                        else
                        {
                            var typeInfo = reader.ResolveTypeInfo(member.MemberType);
                            value = typeInfo.ReadAsObject(reader);
                        }
                    }
                    catch (TomlException ex) when (reader.TryRecoverValue(ex, valueStartState))
                    {
                        continue;
                    }

                    if (value is null && member.DisallowNullOnDeserialize)
                    {
                        throw CreateNullForNonNullableMemberException(reader, name);
                    }

                    (memberValues ??= new object?[_members.Count])[memberIndex] = value;
                    continue;
                }

                // Extension data is collected here and added to the member once the instance exists
                if (_extensionDataIndex == -1)
                {
                    SkipUnmappedMember(reader, name);
                }
                else
                {
                    var extensionValueStartState = reader.CurrentState;
                    object? extensionValue;
                    try
                    {
                        extensionValue = ReadExtensionValue(reader);
                    }
                    catch (TomlException ex) when (reader.TryRecoverValue(ex, extensionValueStartState))
                    {
                        continue;
                    }

                    (extensionData ??= new Dictionary<string, object?>(StringComparer.Ordinal))[name] = extensionValue;
                }
            }

            var tableEnd = reader.CurrentState;
            TomlPropertyMetadataCapture.AppendTrailingTriviaAfterEndOfLine(propertiesMetadata, lastPropertyName, reader.CurrentLeadingTrivia);
            reader.Read(); // consume EndTable

            for (var i = 0; i < _parameters.Length; i++)
            {
                if (ctorSeen[i])
                {
                    continue;
                }

                var binding = _parameters[i];
                if (binding.HasDefaultValue)
                {
                    ctorArgs[i] = binding.DefaultValue;
                    continue;
                }

                if (!Options.RespectRequiredConstructorParameters)
                {
                    ctorArgs[i] = binding.ParameterType.IsValueType ? Activator.CreateInstance(binding.ParameterType) : null;
                    continue;
                }

                // The end of the table has the span of whatever follows it, possibly another table
                var message = $"Missing required constructor parameter '{binding.KeyName}' when deserializing '{Type.FullName}'.";
                reader.OperationState.RecordOrThrow((tableStart.Span ?? tableEnd.Span) is { } span ? new TomlException(span, message) : new TomlException(message));
            }

            ValidateRequiredMembers(reader, memberSeen.Array, memberSeen.Mask, tableStart, tableEnd);

            // The values of this table that have errors are missing, so the instance cannot be created. Errors of the rest of the
            // document do not prevent it.
            reader.OperationState.ThrowIfDiagnosticsSince(diagnosticCount, tableStart);

            object instance;
            try
            {
                // Like ConstructorInfo.Invoke with DoNotWrapExceptions, the invoker does not wrap the exceptions of the constructor
                var invoker = _constructorInvoker ??= ConstructorInvoker.Create(_constructor!);
                instance = invoker.Invoke(ctorArgs.AsSpan(0, _parameters.Length));
            }
            catch (Exception ex)
            {
                throw CreateInstanceException(tableStart.Span ?? tableEnd.Span, ex);
            }
            finally
            {
                Array.Clear(ctorArgs, 0, _parameters.Length);
                ArrayPool<object?>.Shared.Return(ctorArgs);
            }

            if (_invokeOnDeserializing)
            {
                ((ITomlOnDeserializing)instance).OnTomlDeserializing();
            }

            for (var i = 0; i < _members.Count; i++)
            {
                if (!memberSeen[i] || _memberBoundToConstructor[i])
                {
                    continue;
                }

                var member = _members[i];
                if (member.Setter is null)
                {
                    if (member.HasSingleOrArray)
                    {
                        var existingValue = member.Getter(instance);
                        if (existingValue is null)
                        {
                            throw TomlException.CreateConfigurationError($"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but the existing collection is null or cannot be populated.");
                        }

                        if (!reader.OperationState.SingleOrArrayCollections.CanPopulate(member.MemberType, existingValue))
                        {
                            throw TomlException.CreateConfigurationError($"Member '{member.Member.Name}' on '{Type.FullName}' uses [TomlSingleOrArray] but '{member.MemberType.FullName}' doesn't support populating the existing collection.");
                        }

                        reader.OperationState.SingleOrArrayCollections.PopulateExistingFromCollection(member.MemberType, existingValue, memberValues?[i]!);
                    }

                    continue;
                }

                member.Setter(instance, memberValues?[i]);
            }

            if (extensionData is not null && extensionData.Count > 0)
            {
                var dictionary = EnsureExtensionDataDictionary(instance);
                foreach (var pair in extensionData)
                {
                    SetExtensionData(dictionary, pair.Key, pair.Value);
                }
            }

            if (propertiesMetadata is not null)
            {
                Options.MetadataStore!.SetProperties(instance, propertiesMetadata);
            }

            if (_invokeOnDeserialized)
            {
                ((ITomlOnDeserialized)instance).OnTomlDeserialized();
            }

            return instance;
        }

        private bool TryReadTableHeaderExtension(TomlReader reader, object instance, MemberModel member)
        {
            if (member.Converter is not null)
            {
                return false;
            }

            var existingValue = member.Getter(instance);
            if (existingValue is null)
            {
                return false;
            }

            var typeInfo = reader.ResolveTypeInfo(member.MemberType);
            if (!TomlTableHeaderExtensionHelper.TryReadIntoExisting(reader, existingValue, typeInfo, out var populatedValue))
            {
                return false;
            }

            if (member.Setter is not null)
            {
                member.Setter(instance, populatedValue);
                return true;
            }

            if (!ReferenceEquals(existingValue, populatedValue))
            {
                throw reader.CreateException(
                    $"Member '{member.Member.Name}' on '{Type.FullName}' cannot be extended by an additional TOML table definition because '{member.MemberType.FullName}' does not support in-place population.");
            }

            return true;
        }

        private static bool TryReadTableHeaderExtension(TomlReader reader, object?[] values, int index, Type valueType, out object? populatedValue)
        {
            populatedValue = values[index];
            if (populatedValue is null)
            {
                return false;
            }

            var typeInfo = reader.ResolveTypeInfo(valueType);
            return TomlTableHeaderExtensionHelper.TryReadIntoExisting(reader, populatedValue, typeInfo, out populatedValue);
        }

        private static bool TryReadTableHeaderExtension(TomlReader reader, object?[] values, int index, MemberModel member)
        {
            if (member.Converter is not null)
            {
                return false;
            }

            if (!ReflectionObjectTomlTypeInfo.TryReadTableHeaderExtension(reader, values, index, member.MemberType, out var populatedValue))
            {
                return false;
            }

            values[index] = populatedValue;
            return true;
        }

        // The location of the table is only computed when a key is missing: the start of the table, else its end
        // seen is null when the members are in seenMask
        private void ValidateRequiredMembers(TomlReader reader, bool[]? seen, ulong seenMask, TomlReaderState tableStart, TomlReaderState tableEnd)
        {
            for (var i = 0; i < _members.Count; i++)
            {
                // The keys of extension data are the unmapped ones, so it has no key of its own to be missing, like in generated code
                var member = _members[i];
                if (!member.IsRequired || member.IgnoreOnRead || member.IsExtensionData)
                {
                    continue;
                }

                // Every missing key is reported
                if (!(seen is null ? (seenMask & (1UL << i)) != 0 : seen[i]))
                {
                    var span = tableStart.Span ?? tableEnd.Span;
                    var message = $"Missing required TOML key '{member.SerializedName}' when deserializing '{Type.FullName}'.";
                    reader.OperationState.RecordOrThrow(span is { } locatedSpan ? new TomlException(locatedSpan, message) : new TomlException(message));
                }
            }
        }

        // The name of the current property and the index of its member, or -1. A name without escape sequences is looked up without
        // allocating a string: the key of the member is the same string, or the names of the previous document are, when they
        // are not written with the case of the member. expectedMember is the member after the last one found in the table.
        private int FindMember(TomlReader reader, ref int expectedMember, out string name)
        {
            if (reader.TryGetRawPropertyName(out var utf8))
            {
                var names = _expectedNames;
                var index = expectedMember;
                if ((uint)index < (uint)names.Length && names[index] is { } expected && utf8.SequenceEqual(expected.Utf8))
                {
                    expectedMember = index + 1;
                    name = expected.Name;
                    return index;
                }

                if (utf8.Length <= MaxStackallocPropertyNameLength && TryFindMember(reader, utf8, out index, out name!))
                {
                    expectedMember = index + 1;
                    return index;
                }
            }

            name = reader.PropertyName!;
            return _indexByName.TryGetValue(name, out var memberIndex) ? memberIndex : -1;
        }

        private bool TryFindMember(TomlReader reader, ReadOnlySpan<byte> utf8, out int index, [NotNullWhen(true)] out string? name)
        {
            Span<char> chars = stackalloc char[MaxStackallocPropertyNameLength];
            chars = chars[..Encoding.UTF8.GetChars(utf8, chars)];
            if (!_indexByNameLookup.TryGetValue(chars, out name, out index))
            {
                return false;
            }

            if (Options.PropertyNameCaseInsensitive)
            {
                ref var previousName = ref _expectedNames[index];
                name = previousName?.Name;
                if (name is null || !chars.SequenceEqual(name))
                {
                    name = reader.PropertyName!;
                    previousName = new ExpectedName(name);
                }
            }

            return true;
        }

        // A name and its UTF-8 bytes, which are compared with the bytes of the keys
        private sealed class ExpectedName(string name)
        {
            public string Name { get; } = name;

            public byte[] Utf8 { get; } = Encoding.UTF8.GetBytes(name);
        }

        // The member with the exact name of the parameter, else the first one in declaration order whose name only differs by case,
        // like generated code. The members are in the order they are written, which can be another one.
        private int FindMemberIndexByClrName(string parameterName)
        {
            var result = -1;
            for (var i = 0; i < _members.Count; i++)
            {
                var name = _members[i].Member.Name;
                if (string.Equals(name, parameterName, StringComparison.Ordinal))
                {
                    return i;
                }

                if (string.Equals(name, parameterName, StringComparison.OrdinalIgnoreCase) &&
                    (result < 0 || GetDeclarationOrder(_members[i]).CompareTo(GetDeclarationOrder(_members[result])) < 0))
                {
                    result = i;
                }
            }

            return result;
        }

        private readonly record struct ParameterBinding(string KeyName, Type ParameterType, bool HasDefaultValue, object? DefaultValue, int? MemberIndex, string? ParameterName = null, bool DisallowNull = false);
    }
}
