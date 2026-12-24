using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.NuGetPackageValidation.Tests;

/// <summary>Writes an assembly without any type, its portable PDB, and the packages that contain them. The fuzz project also compiles this file.</summary>
internal sealed class TestAssembly
{
    public static readonly Guid CSharp = new("3f5162f8-07c6-11d3-9053-00c04fa302a1");
    public static readonly Guid FSharp = new("ab4f38c9-b6e6-43ba-be3b-58080b2ccce3");
    public static readonly Guid Sha1 = new("ff1816ec-aa5e-4d10-87f7-6f4963833460");
    public static readonly Guid Sha256 = new("8829d00f-11b8-4213-878b-770e8597ac16");

    private static readonly Guid SourceLinkId = new("cc110556-a091-4d38-9fec-25ab9a351a6a");
    private static readonly Guid CompilerFlagsId = new("b5feec05-8cd0-4a83-96da-466284bb4bd8");

    public string? Culture { get; init; }

    /// <summary>The value of the <c>DebuggableAttribute</c> of the assembly, as the compiler writes it.</summary>
    public byte[]? DebuggableAttribute { get; init; }

    public bool EmbedPdb { get; init; } = true;

    public string? CompilerVersion { get; init; } = "2";

    /// <summary>The Source Link data. It does not have to be valid.</summary>
    public string? SourceLink { get; init; }

    public IReadOnlyList<Document> Documents { get; init; } = [];

    internal sealed record Document(string Name, byte[] Hash, Guid HashAlgorithm, Guid Language)
    {
        public static Document Create(string name, string content) => new(name, SHA256.HashData(Encoding.UTF8.GetBytes(content)), Sha256, CSharp);
    }

    public (byte[] Assembly, byte[] Pdb) Build()
    {
        var pdb = BuildPdb(out var pdbId);
        var debugDirectory = new DebugDirectoryBuilder();
        debugDirectory.AddCodeViewEntry("Sample.pdb", pdbId, portablePdbVersion: 0x0100);
        if (EmbedPdb)
        {
            var embeddedPdb = new BlobBuilder();
            embeddedPdb.WriteBytes(pdb);
            debugDirectory.AddEmbeddedPortablePdbEntry(embeddedPdb, portablePdbVersion: 0x0100);
        }

        var metadata = new MetadataBuilder();
        metadata.AddModule(generation: 0, metadata.GetOrAddString("Sample.dll"), metadata.GetOrAddGuid(new Guid("7c5a1f3e-0000-4000-8000-000000000001")), encId: default, encBaseId: default);
        var assembly = metadata.AddAssembly(metadata.GetOrAddString("Sample"), new Version(1, 0, 0, 0), Culture is null ? default : metadata.GetOrAddString(Culture), publicKey: default, flags: default, AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(attributes: default, @namespace: default, metadata.GetOrAddString("<Module>"), baseType: default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        if (DebuggableAttribute is not null)
        {
            AddDebuggableAttribute(metadata, assembly, DebuggableAttribute);
        }

        var pe = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage), new MetadataRootBuilder(metadata), ilStream: new BlobBuilder(), debugDirectoryBuilder: debugDirectory, deterministicIdProvider: CreateContentId).Serialize(pe);
        return (pe.ToArray(), pdb);
    }

    private static void AddDebuggableAttribute(MetadataBuilder metadata, AssemblyDefinitionHandle assembly, byte[] value)
    {
        var runtime = metadata.AddAssemblyReference(metadata.GetOrAddString("System.Runtime"), new Version(8, 0, 0, 0), culture: default, publicKeyOrToken: default, flags: default, hashValue: default);
        var attribute = metadata.AddTypeReference(runtime, metadata.GetOrAddString("System.Diagnostics"), metadata.GetOrAddString("DebuggableAttribute"));
        var debuggingModes = metadata.AddTypeReference(attribute, @namespace: default, metadata.GetOrAddString("DebuggingModes"));

        // The prolog, the arguments (two booleans, or an enumeration whose type is int), and the number of named arguments
        var hasTwoBooleans = value.Length == 6;
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature(isInstanceMethod: true).Parameters(
            hasTwoBooleans ? 2 : 1,
            returnType => returnType.Void(),
            parameters =>
            {
                if (hasTwoBooleans)
                {
                    parameters.AddParameter().Type().Boolean();
                    parameters.AddParameter().Type().Boolean();
                }
                else
                {
                    parameters.AddParameter().Type().Type(debuggingModes, isValueType: true);
                }
            });

        var constructor = metadata.AddMemberReference(attribute, metadata.GetOrAddString(".ctor"), metadata.GetOrAddBlob(signature));
        metadata.AddCustomAttribute(assembly, constructor, metadata.GetOrAddBlob(value));
    }

    private byte[] BuildPdb(out BlobContentId id)
    {
        var metadata = new MetadataBuilder();
        foreach (var document in Documents)
        {
            metadata.AddDocument(metadata.GetOrAddDocumentName(document.Name), metadata.GetOrAddGuid(document.HashAlgorithm), metadata.GetOrAddBlob(document.Hash), metadata.GetOrAddGuid(document.Language));
        }

        if (SourceLink is not null)
        {
            metadata.AddCustomDebugInformation(EntityHandle.ModuleDefinition, metadata.GetOrAddGuid(SourceLinkId), metadata.GetOrAddBlob(Encoding.UTF8.GetBytes(SourceLink)));
        }

        if (CompilerVersion is not null)
        {
            metadata.AddCustomDebugInformation(EntityHandle.ModuleDefinition, metadata.GetOrAddGuid(CompilerFlagsId), metadata.GetOrAddBlob(Encoding.UTF8.GetBytes("version\0" + CompilerVersion + "\0language\0C#\0")));
        }

        var rowCounts = new int[MetadataTokens.TableCount];
        rowCounts[(int)TableIndex.Module] = 1;
        var pdb = new BlobBuilder();
        id = new PortablePdbBuilder(metadata, [.. rowCounts], entryPoint: default, CreateContentId).Serialize(pdb);
        return pdb.ToArray();
    }

    private static BlobContentId CreateContentId(IEnumerable<Blob> content)
    {
        return BlobContentId.FromHash(SHA256.HashData(content.SelectMany(blob => blob.GetBytes()).ToArray()));
    }

    /// <summary>Creates a package with a valid nuspec and the files.</summary>
    /// <param name="metadata">The XML elements to add to the metadata of the nuspec.</param>
    /// <param name="files">The path and the content of the files.</param>
    public static byte[] CreatePackage(string metadata, params ReadOnlySpan<(string Path, byte[] Content)> files)
    {
        var nuspec = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
              <metadata>
                <id>Sample</id>
                <version>1.0.0</version>
                <authors>Sample author</authors>
                <description>Sample description</description>
            {metadata}
              </metadata>
            </package>
            """;
        return CreateArchive([("Sample.nuspec", Encoding.UTF8.GetBytes(nuspec)), .. files]);
    }

    public static byte[] CreateArchive(params ReadOnlySpan<(string Path, byte[] Content)> files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                // The entries are not compressed, so that the bytes of the files are in the package
                var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var entryStream = entry.Open();
                entryStream.Write(content);
            }
        }

        return stream.ToArray();
    }
}
