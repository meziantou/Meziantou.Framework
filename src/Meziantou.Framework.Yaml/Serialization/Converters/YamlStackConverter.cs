namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <remarks>A stack is enumerated from its top, so the elements are pushed back in reverse order.</remarks>
internal sealed class YamlStackConverter<TElement> : YamlConstructedSequenceConverter<Stack<TElement>?, TElement>
{
    protected override string DisplayName => "Stack";

    protected override Stack<TElement> Create(List<TElement> elements)
    {
        elements.Reverse();
        return new(elements);
    }

    protected override Stack<TElement>? CreateEmpty() => new();

    protected override void Fill(Stack<TElement>? collection, List<TElement> elements)
    {
        for (var i = elements.Count - 1; i >= 0; i--)
        {
            collection!.Push(elements[i]);
        }
    }

    protected override bool IsNull(Stack<TElement>? value) => value is null;

    protected override IEnumerable<TElement> GetElements(Stack<TElement>? value) => value!;
}
