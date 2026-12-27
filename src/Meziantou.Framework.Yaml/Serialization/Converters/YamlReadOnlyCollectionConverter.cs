using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Converts a custom sequence created from its elements, see <see cref="YamlReadOnlyCollectionShape"/>.</summary>
internal sealed class YamlReadOnlyCollectionConverter<TCollection, TElement> : YamlConstructedSequenceConverter<TCollection, TElement>
{
    private readonly Func<List<TElement>, TCollection>? _create;

    /// <param name="factory">A constructor or a static method that accepts the elements, or null when the collection can only be written.</param>
    public YamlReadOnlyCollectionConverter(MethodBase? factory)
    {
        if (factory is null)
            return;

        var acceptsArray = factory.GetParameters()[0].ParameterType.IsArray;
        _create = elements =>
        {
            object?[] arguments = [acceptsArray ? elements.ToArray() : elements];
            return (TCollection)YamlReadOnlyCollectionFactory.Invoke(factory, arguments);
        };
    }

    protected override string DisplayName => typeof(TCollection).ToString();

    protected override TCollection Create(List<TElement> elements)
        => _create is not null ? _create(elements) : throw YamlReadOnlyCollectionFactory.CreateNotSupportedException(typeof(TCollection));

    protected override bool IsNull(TCollection value) => value is null;

    protected override IEnumerable<TElement> GetElements(TCollection value) => (IEnumerable<TElement>)value!;
}
