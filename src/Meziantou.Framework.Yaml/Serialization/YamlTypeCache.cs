using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Yaml.Serialization;

/// <summary>A thread-safe cache of a value per type that does not keep a type of a collectible assembly from being unloaded.</summary>
/// <remarks>
/// The caches of an options instance live as long as the options, and the default options live as long as the
/// application. A type of a collectible assembly is therefore held weakly, with its value alive only as long as the
/// type. Any other type is never unloaded and is held by a dictionary, which a lookup finds in less time than a weak
/// table: the serializer looks up the converter of each value of an untyped collection. Hardly any application has
/// collectible types, so the weak table is created when the first one comes.
/// </remarks>
/// <typeparam name="TValue">The type of the cached values.</typeparam>
internal sealed class YamlTypeCache<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TValue>
    where TValue : class?
{
    private readonly ConcurrentDictionary<Type, TValue> _values = new();
    private ConditionalWeakTable<Type, TValue>? _collectibleValues;

    public bool TryGetValue(Type type, [MaybeNullWhen(false)] out TValue value)
    {
        if (_values.TryGetValue(type, out value))
        {
            return true;
        }

        var collectibleValues = Volatile.Read(ref _collectibleValues);
        if (collectibleValues is null)
        {
            value = default;
            return false;
        }

        return collectibleValues.TryGetValue(type, out value);
    }

    /// <summary>Keeps <paramref name="value"/> for <paramref name="type"/> unless another thread added one first, and returns the value that is kept.</summary>
    public TValue GetOrAdd(Type type, TValue value)
    {
        if (!type.IsCollectible)
        {
            return _values.GetOrAdd(type, value);
        }

        var collectibleValues = Volatile.Read(ref _collectibleValues)
            ?? Interlocked.CompareExchange(ref _collectibleValues, new ConditionalWeakTable<Type, TValue>(), comparand: null)
            ?? _collectibleValues;
        return collectibleValues.GetValue(type, _ => value);
    }
}
