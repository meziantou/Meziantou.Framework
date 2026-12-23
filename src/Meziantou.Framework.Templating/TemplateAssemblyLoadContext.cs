using System.Reflection;
using System.Runtime.Loader;

namespace Meziantou.Framework.Templating;

/// <summary>
/// The load context of a compiled template. The compiler knows the references of the template, but the runtime does not:
/// this context gives it the assemblies that the application added, then the files that nothing else provides.
/// </summary>
internal sealed class TemplateAssemblyLoadContext : AssemblyLoadContext
{
    // The assemblies that this thread is asking the application for
    [ThreadStatic]
    private static HashSet<(TemplateAssemblyLoadContext Context, string AssemblyName)>? s_pendingRequests;

    private readonly Assembly[] _assemblies;
    private readonly ReferencedFile[] _files;

    /// <param name="name">The name of the context.</param>
    /// <param name="assemblies">The loaded assemblies that the template must share with the application, so that both use the same types.</param>
    /// <param name="files">The other assemblies that the template references.</param>
    public TemplateAssemblyLoadContext(string name, Assembly[] assemblies, ReferencedFile[] files)
        : base(name, isCollectible: true)
    {
        _assemblies = assemblies;
        _files = files;
        if (files.Length > 0)
        {
            Resolving += (_, assemblyName) => LoadFromFiles(assemblyName);
        }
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

    private Assembly? LoadFromFiles(AssemblyName assemblyName)
    {
        if (FindFile(assemblyName) is not { } file)
            return null;

        // The runtime raises AppDomain.AssemblyResolve after the Resolving event, and does not accept an assembly of a collectible
        // context from it. So, the handlers of the application only come first when this event asks the runtime for the assembly again.
        var request = (this, assemblyName.FullName);
        var pendingRequests = s_pendingRequests ??= [];
        if (!pendingRequests.Add(request))
            return null;

        try
        {
            return LoadFromAssemblyName(assemblyName);
        }
        catch (FileNotFoundException)
        {
            return file.Load(this);
        }
        finally
        {
            pendingRequests.Remove(request);
        }
    }

    private ReferencedFile? FindFile(AssemblyName assemblyName)
    {
        ReferencedFile? result = null;
        foreach (var file in _files)
        {
            if (file.GetAssemblyName() is not { } name || !IsMatch(assemblyName, name))
                continue;

            if (name.Version == assemblyName.Version)
                return file;

            result ??= file;
        }

        return result;
    }

    private static bool IsMatch(AssemblyName requested, AssemblyName candidate)
    {
        return string.Equals(requested.Name, candidate.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(requested.CultureName ?? "", candidate.CultureName ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
