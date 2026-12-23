using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Meziantou.Framework.Templating;

/// <summary>
/// An assembly that a template references by path. The file can change, or be deleted, between the build of the template and its
/// first use of the assembly: this class keeps the content that the compiler read until the assembly is loaded.
/// </summary>
/// <param name="path">The full path of the file.</param>
internal sealed class ReferencedFile(string path)
{
    private readonly Lock _lock = new();
    private byte[]? _image;
    private AssemblyName? _assemblyName;

    /// <summary>Gets the content of the file. It is empty until <see cref="Read"/> is called.</summary>
    public ImmutableArray<byte> Image => ImmutableCollectionsMarshal.AsImmutableArray(_image ?? []);

    public void Read() => _image = File.ReadAllBytes(path);

    /// <summary>Gets the name of the assembly.</summary>
    /// <returns>The name, or <see langword="null"/> when the file is not an assembly, or when it cannot be read: the compiler reports the files that it cannot read, so it did not need this one.</returns>
    public AssemblyName? GetAssemblyName()
    {
        // Two threads can run the template for the first time
        lock (_lock)
        {
            if (_assemblyName is not null)
                return _assemblyName;

            try
            {
                if (_image is null)
                {
                    Read();
                }

                using var reader = new PEReader(Image);
                if (reader.HasMetadata && reader.GetMetadataReader() is { IsAssembly: true } metadata)
                {
                    _assemblyName = metadata.GetAssemblyDefinition().GetAssemblyName();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
            }

            return _assemblyName;
        }
    }

    /// <summary>Loads the assembly, whose name must be known.</summary>
    /// <param name="context">The context to load the assembly into. It must always be the same one.</param>
    public Assembly Load(AssemblyLoadContext context)
    {
        lock (_lock)
        {
            // The runtime keeps an unloaded context until nothing uses its assemblies: a field with the assembly would keep both forever
            var fullName = _assemblyName!.FullName;
            if (context.Assemblies.FirstOrDefault(assembly => assembly.FullName == fullName) is { } loadedAssembly)
                return loadedAssembly;

            // LoadFromAssemblyPath locks the file on Windows. When the file changes, it also returns the image that another context
            // loaded from the same path.
            using var image = new MemoryStream(_image!);
            using var symbols = ReadSymbols();
            var result = context.LoadFromStream(image, symbols);
            _image = null;
            return result;
        }
    }

    /// <summary>Reads the symbols of the image, which only add the source files and the lines to the stack traces: the assembly is loaded without them when they cannot be read.</summary>
    private MemoryStream? ReadSymbols()
    {
        byte[]? symbols = null;
        try
        {
            using var reader = new PEReader(Image);

            // This method checks that the symbols are the ones of the image. It does not call back for the symbols that the image embeds.
            if (!reader.TryOpenAssociatedPortablePdb(path, OpenSymbols, out var provider, out _))
                return null;

            provider?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return null;
        }

        return symbols is null ? null : new MemoryStream(symbols);

        MemoryStream? OpenSymbols(string symbolPath)
        {
            if (!File.Exists(symbolPath))
                return null;

            symbols = File.ReadAllBytes(symbolPath);
            return new MemoryStream(symbols);
        }
    }
}
