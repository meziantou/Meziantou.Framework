namespace Meziantou.Framework.Templating;

public sealed class ArgumentCollection : FreezableCollection<TemplateArgument>
{
    protected override void ValidateItem(TemplateArgument item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(item.Name);

        // The name is written in the generated code
        if (!CSharpIdentifier.IsValid(item.Name))
            throw new ArgumentException($"The argument name '{item.Name}' is not a valid C# identifier.", nameof(item));
    }
}
