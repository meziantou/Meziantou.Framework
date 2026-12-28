using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

internal static class YamlReadOnlyCollectionFactory
{
    public static object Invoke(MethodBase factory, object?[] arguments)
        => factory is ConstructorInfo constructor
            ? constructor.Invoke(BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null)
            : factory.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null)!;

    public static NotSupportedException CreateNotSupportedException(Type type)
        => new($"Type '{type}' cannot be deserialized: it has no public constructor that accepts its content. Add a constructor whose only parameter is an IEnumerable<T>, or an IReadOnlyDictionary<TKey, TValue> for a dictionary, or register a converter.");
}
