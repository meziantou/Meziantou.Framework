namespace Meziantou.Framework.Templating;

/// <summary>Represents a directive block in a template.</summary>
public class DirectiveBlock : TemplateBlock
{
    /// <summary>Initializes a new instance of the <see cref="DirectiveBlock"/> class.</summary>
    /// <param name="template">The template that contains this block.</param>
    /// <param name="text">The directive content without the directive marker.</param>
    /// <param name="index">The index of this block in the template.</param>
    /// <param name="name">The directive name.</param>
    /// <param name="value">The directive value.</param>
    public DirectiveBlock(Template template, string text, int index, string name, string value)
        : base(template, text, index)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets the directive name.</summary>
    public string Name { get; }

    /// <summary>Gets the directive value.</summary>
    public string Value { get; }

    public override bool WritesOutput => false;

    /// <summary>Builds the C# code for this directive block.</summary>
    /// <returns>An empty string as directives are not emitted as executable code by default.</returns>
    public override string BuildCode()
    {
        return string.Empty;
    }

    /// <summary>Applies the directive to the template.</summary>
    /// <exception cref="TemplateException">The value of the directive is not valid.</exception>
    public virtual void ApplyDirective()
    {
        if (string.Equals(Name, "using", StringComparison.OrdinalIgnoreCase))
        {
            // In C#, the directive ends with a semicolon
            Template.Usings.Add(GetRequiredValue(Value.TrimEnd([';', ' ', '\t', '\r', '\n'])));
        }
        else if (string.Equals(Name, "inherits", StringComparison.OrdinalIgnoreCase))
        {
            Template.BaseClassFullTypeName = Value;
        }
        else if (string.Equals(Name, "implements", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var @interface in Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                Template.ImplementedInterfaces.Add(@interface);
            }
        }
        else if (string.Equals(Name, "reference", StringComparison.OrdinalIgnoreCase))
        {
            Template.AssemblyReferences.Add(ParseAssemblyReference(GetRequiredValue(Value)));
        }
        else if (string.Equals(Name, "include", StringComparison.OrdinalIgnoreCase))
        {
            Template.IncludedSourceFiles.Add(GetRequiredValue(Value));
        }
    }

    private string GetRequiredValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new TemplateException($"The directive '{Name}' must have a value.");

        return value;
    }

    private static AssemblyReference ParseAssemblyReference(string value)
    {
        var trimmedValue = value.Trim();
        const string AliasPrefix = "alias=";
        if (trimmedValue.StartsWith(AliasPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var aliasSeparatorIndex = trimmedValue.IndexOfAny([' ', '\t']);
            if (aliasSeparatorIndex <= AliasPrefix.Length)
                throw new TemplateException("The alias of a reference directive must have a value, followed by the path of the assembly.");

            var alias = trimmedValue[AliasPrefix.Length..aliasSeparatorIndex];
            var path = trimmedValue[(aliasSeparatorIndex + 1)..].TrimStart();
            return new AssemblyReference(path, alias);
        }

        return new AssemblyReference(trimmedValue);
    }
}
