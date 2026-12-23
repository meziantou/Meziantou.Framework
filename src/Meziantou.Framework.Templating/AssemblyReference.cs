using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Meziantou.Framework.Templating;

public sealed record class AssemblyReference
{
    public AssemblyReference(string path, string? alias = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (alias is not null)
        {
            if (string.IsNullOrWhiteSpace(alias))
                throw new ArgumentException("Alias cannot be empty or whitespace.", nameof(alias));

            // The alias is written in the generated code
            if (!CSharpIdentifier.IsValid(alias))
                throw new ArgumentException($"The alias '{alias}' is not a valid C# identifier.", nameof(alias));

            alias = CSharpIdentifier.RemoveEscape(alias);
        }

        Path = path;
        Alias = alias;
    }

    internal AssemblyReference(Assembly assembly, string? alias)
        : this(assembly.Location, alias)
    {
        Assembly = assembly;
    }

    public string Path { get; }
    public string? Alias { get; }

    /// <summary>Gets the assembly that the application added, which the template must use instead of loading <see cref="Path"/> again.</summary>
    internal Assembly? Assembly { get; }

    public static AssemblyReference From(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return From(type.Assembly);
    }

    public static AssemblyReference From(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return new AssemblyReference(assembly, alias: null);
    }

    public static AssemblyReference From(Module module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return From(module.Assembly);
    }

    // A reference is a path and an alias, whether it was created from a path or from an assembly
    public bool Equals([NotNullWhen(true)] AssemblyReference? other)
        => other is not null && string.Equals(Path, other.Path, StringComparison.Ordinal) && string.Equals(Alias, other.Alias, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Path, Alias);
}
