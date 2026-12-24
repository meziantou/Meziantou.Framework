using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>What the PDB of an assembly tells about its compilation.</summary>
/// <param name="LanguageVersion">The version of C#, or <see langword="null"/> when unknown.</param>
/// <param name="Defines">The preprocessor symbols, or <see langword="null"/> when unknown.</param>
/// <param name="DocumentHashes">The SHA-256 hash of the source files, as uppercase hexadecimal strings, by their path in the PDB.</param>
internal sealed record PdbInformation(Version? LanguageVersion, string[]? Defines, IReadOnlyDictionary<string, string> DocumentHashes)
{
    private static readonly Guid CompilationOptionsGuid = new(0xB5FEEC05, 0x8CD0, 0x4A83, 0x96, 0xDA, 0x46, 0x62, 0x84, 0xBB, 0x4B, 0xD8) /* B5FEEC05-8CD0-4A83-96DA-466284BB4BD8 */;
    private static readonly Guid Sha256Guid = new(0x8829D00F, 0x11B8, 0x4213, 0x87, 0x8B, 0x77, 0x0E, 0x85, 0x97, 0xAC, 0x16) /* 8829D00F-11B8-4213-878B-770E8597AC16 */;
    private static readonly ConcurrentDictionary<string, PdbInformation> Cache = new(StringComparer.Ordinal);

    public static PdbInformation Unknown { get; } = new(LanguageVersion: null, Defines: null, new Dictionary<string, string>(StringComparer.Ordinal));

    public static PdbInformation Get(string? assemblyLocation)
    {
        if (assemblyLocation is null)
            return Unknown;

        return Cache.GetOrAdd(assemblyLocation, static assemblyLocation => Read(assemblyLocation, ReadInformation) ?? Unknown);
    }

    /// <summary>
    /// Returns the last line of the statement of a method that starts at a position, or <see langword="null"/> when the
    /// PDB cannot tell. A stack frame only gives the start of the statement.
    /// </summary>
    public static int? GetStatementEndLine(MethodBase method, int startLine, int startColumn)
    {
        int metadataToken;
        string assemblyLocation;
        try
        {
            metadataToken = method.MetadataToken;
            assemblyLocation = method.Module.Assembly.Location;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // A dynamic method
            return null;
        }

        if (string.IsNullOrEmpty(assemblyLocation))
            return null;

        return Read(assemblyLocation, reader => ReadStatementEndLine(reader, metadataToken, startLine, startColumn));
    }

    private static int? ReadStatementEndLine(MetadataReader reader, int metadataToken, int startLine, int startColumn)
    {
        var handle = ((MethodDefinitionHandle)MetadataTokens.EntityHandle(metadataToken)).ToDebugInformationHandle();
        int? result = null;
        foreach (var sequencePoint in reader.GetMethodDebugInformation(handle).GetSequencePoints())
        {
            if (!sequencePoint.IsHidden && sequencePoint.StartLine == startLine && sequencePoint.StartColumn == startColumn && !(sequencePoint.EndLine <= result))
            {
                result = sequencePoint.EndLine;
            }
        }

        return result;
    }

    private static PdbInformation ReadInformation(MetadataReader reader)
    {
        var documentHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var handle in reader.Documents)
        {
            var document = reader.GetDocument(handle);
            if (!document.Hash.IsNil && reader.GetGuid(document.HashAlgorithm) == Sha256Guid)
            {
                documentHashes[reader.GetString(document.Name)] = Convert.ToHexString(reader.GetBlobBytes(document.Hash));
            }
        }

        foreach (var handle in reader.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
        {
            var customDebugInformation = reader.GetCustomDebugInformation(handle);
            if (reader.GetGuid(customDebugInformation.Kind) != CompilationOptionsGuid)
                continue;

            Version? languageVersion = null;
            string[]? defines = null;

            // Compiler flag bytes are UTF-8 null-terminated key-value pairs
            var blobReader = reader.GetBlobReader(customDebugInformation.Value);
            var nullIndex = blobReader.IndexOf(0);
            while (nullIndex >= 0)
            {
                var key = blobReader.ReadUTF8(nullIndex);
                blobReader.ReadByte();

                nullIndex = blobReader.IndexOf(0);
                if (nullIndex < 0)
                    break;

                var value = blobReader.ReadUTF8(nullIndex);
                blobReader.ReadByte();

                nullIndex = blobReader.IndexOf(0);
                switch (key)
                {
                    case "define":
                        defines = value.Split(',');
                        break;

                    case "language-version":
                        // "preview" has no exact version, but it is at least 12.0 as the minimum supported TFM is .NET 8, which requires C# 12.
                        languageVersion = Version.TryParse(value, out var version) ? version : value is "preview" ? new Version(12, 0) : null;
                        break;
                }
            }

            return new PdbInformation(languageVersion, defines, documentHashes);
        }

        return new PdbInformation(LanguageVersion: null, Defines: null, documentHashes);
    }

    private static T? Read<T>(string assemblyLocation, Func<MetadataReader, T> read)
    {
        try
        {
            using var stream = File.OpenRead(assemblyLocation);
            using var reader = new PEReader(stream);
            if (!reader.TryOpenAssociatedPortablePdb(assemblyLocation, File.OpenRead, out var metadataReaderProvider, out _) || metadataReaderProvider is null)
            {
                metadataReaderProvider?.Dispose();
                return default;
            }

            using (metadataReaderProvider)
            {
                return read(metadataReaderProvider.GetMetadataReader());
            }
        }
        catch
        {
            return default;
        }
    }
}
