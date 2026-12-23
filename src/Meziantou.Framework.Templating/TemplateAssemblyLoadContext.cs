using System.Reflection;
using System.Runtime.Loader;
using System.Security;

namespace Meziantou.Framework.Templating;

/// <summary>
/// The load context of a compiled template. The compiler knows the references of the template, but the runtime does not:
/// this context gives it the assemblies that the application added, then the files that no other context provides.
/// </summary>
internal sealed class TemplateAssemblyLoadContext : AssemblyLoadContext
{
    private readonly Assembly[] _assemblies;
    private readonly string[] _paths;

    /// <param name="name">The name of the context.</param>
    /// <param name="assemblies">The loaded assemblies that the template must share with the application, so that both use the same types.</param>
    /// <param name="paths">The full paths of the other assemblies that the template references.</param>
    public TemplateAssemblyLoadContext(string name, Assembly[] assemblies, string[] paths)
        : base(name, isCollectible: true)
    {
        _assemblies = assemblies;
        _paths = paths;
        Resolving += (_, assemblyName) => LoadFromReferences(assemblyName);
    }

    // Called before the default context, which could load another copy of an assembly that comes from a plugin
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        Assembly? result = null;
        foreach (var assembly in _assemblies)
        {
            var name = assembly.GetName();
            if (!IsMatch(assemblyName, name))
                continue;

            if (name.Version == assemblyName.Version)
                return assembly;

            result ??= assembly;
        }

        return result;
    }

    // Called when neither this context nor the default one knows the assembly
    private Assembly? LoadFromReferences(AssemblyName assemblyName)
    {
        string? result = null;
        foreach (var path in _paths)
        {
            AssemblyName name;
            try
            {
                name = AssemblyName.GetAssemblyName(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or SecurityException)
            {
                continue;
            }

            if (!IsMatch(assemblyName, name))
                continue;

            if (name.Version == assemblyName.Version)
                return LoadFile(path);

            result ??= path;
        }

        return result is null ? null : LoadFile(result);
    }

    // LoadFromAssemblyPath locks the file on Windows. When the file changes, it also returns the image that another context loaded
    // from the same path, which is not the assembly that the compiler read.
    private Assembly LoadFile(string path)
    {
        using var assembly = new MemoryStream(File.ReadAllBytes(path));
        var symbolPath = Path.ChangeExtension(path, ".pdb");
        using var symbols = File.Exists(symbolPath) ? new MemoryStream(File.ReadAllBytes(symbolPath)) : null;
        return LoadFromStream(assembly, symbols);
    }

    private static bool IsMatch(AssemblyName requested, AssemblyName candidate)
    {
        return string.Equals(requested.Name, candidate.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(requested.CultureName ?? "", candidate.CultureName ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
