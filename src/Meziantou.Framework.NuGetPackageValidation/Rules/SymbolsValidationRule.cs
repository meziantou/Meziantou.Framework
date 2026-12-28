using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Data;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.NuGetPackageValidation.Rules;

internal sealed partial class SymbolsValidationRule : NuGetPackageValidationRule
{
    private static readonly Guid SourceLinkId = new(0xCC110556, 0xA091, 0x4D38, 0x9F, 0xEC, 0x25, 0xAB, 0x9A, 0x35, 0x1A, 0x6A);
    private static readonly Guid EmbeddedSourceId = new(0x0E8A571B, 0x6926, 0x466E, 0xB4, 0xAD, 0x8A, 0xB0, 0x46, 0x11, 0xF5, 0xFE);
    private static readonly Guid CompilerFlagsId = new(0xB5FEEC05, 0x8CD0, 0x4A83, 0x96, 0xDA, 0x46, 0x62, 0x84, 0xBB, 0x4B, 0xD8);
    // https://github.com/dotnet/runtime/blob/18d0ead1f33808def27f8b57ccd907ec9efb14ac/docs/design/specs/PortablePdb-Metadata.md#document-table-0x30
    private static readonly Guid HashAlgorithmSha1 = new(0xFF1816EC, 0xAA5E, 0x4D10, 0x87, 0xF7, 0x6F, 0x49, 0x63, 0x83, 0x34, 0x60);
    private static readonly Guid HashAlgorithmSha256 = new(0x8829D00F, 0x11B8, 0x4213, 0x87, 0x8B, 0x77, 0x0E, 0x85, 0x97, 0xAC, 0x16);
    private static readonly Guid FSharpLanguageId = new(0xAB4F38C9, 0xB6E6, 0x43BA, 0xBE, 0x3B, 0x58, 0x08, 0x0B, 0x2C, 0xCC, 0xE3);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "False-positive")]
    public override async Task ExecuteAsync(NuGetPackageValidationContext context)
    {
        var allItems = new List<string>();
        var groups = await context.Package.GetLibItemsAsync(context.CancellationToken).ConfigureAwait(false);
        foreach (var group in groups)
        {
            allItems.AddRange(group.Items);
        }

        var analyzers = await context.Package.GetFilesAsync("analyzers", context.CancellationToken).ConfigureAwait(false);
        allItems.AddRange(analyzers);

        using var downloader = new SourceFileDownloader(context);
        foreach (var item in allItems)
        {
            var itemExtension = Path.GetExtension(item);
            if (string.Equals(itemExtension, ".dll", StringComparison.OrdinalIgnoreCase) || string.Equals(itemExtension, ".exe", StringComparison.OrdinalIgnoreCase))
            {
                // Symbols can be embedded, in a pdb file next to the dll, or in a snupkg file, or from a symbol server
                var pdbPath = Path.ChangeExtension(item, ".pdb");
                MemoryStream? dllStream = null;
                Stream? pdbStream = null;
                PEReader? peReader = null;
                MetadataReaderProvider? metadataReaderProvider = null;
                List<string>? symbolServerErrors = null;
                try
                {
                    dllStream = await ReadAssemblyAsync(context, item).ConfigureAwait(false);
                    if (!IsDotNetMainAssembly(context, item, dllStream))
                        continue;

                    dllStream.Seek(0, SeekOrigin.Begin);
                    peReader = new PEReader(dllStream);
                    ImmutableArray<DebugDirectoryEntry> entries;
                    DebugDirectoryEntry codeViewEntry;
                    CodeViewDebugDirectoryData codeViewData;
                    PdbChecksumDebugDirectoryData[] pdbChecksums;
                    try
                    {
                        entries = peReader.ReadDebugDirectory();
                        codeViewEntry = entries.FirstOrDefault(e => e.IsPortableCodeView);
                        codeViewData = codeViewEntry.DataSize != 0 ? peReader.ReadCodeViewDebugDirectoryData(codeViewEntry) : default;
                        pdbChecksums = entries.Where(e => e.Type == DebugDirectoryEntryType.PdbChecksum).Select(peReader.ReadPdbChecksumDebugDirectoryData).ToArray();
                    }
                    catch (Exception ex) when (IsInvalidImageException(ex))
                    {
                        context.ReportError(ErrorCodes.SymbolsNotFound, $"Symbol file not found (the debug directory of the assembly is not valid: {ex.Message})", fileName: item);
                        continue;
                    }

                    // Try to load embedded pdb
                    var entry = entries.Where(de => de.Type == DebugDirectoryEntryType.EmbeddedPortablePdb).ToArray();
                    if (entry.Length > 0 && GetEmbeddedPdbSize(dllStream, entry[0]) > context.MaxFileSize)
                        throw CreateTooLargeException($"The symbol file embedded in '{item}'", context.MaxFileSize);

                    try
                    {
                        if (entry.Length > 0)
                        {
                            metadataReaderProvider = peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry[0]);
                        }
                    }
                    catch
                    {
                    }

                    // load pdb next to the file if a portable pdb is expected
                    if (metadataReaderProvider is null && codeViewEntry.DataSize != 0)
                    {
                        pdbStream = await TryReadPackageFileAsync(context, context.Package, pdbPath).ConfigureAwait(false);

                        // load pdb from the symbol package
                        if (pdbStream is null && context.SymbolPackage is not null)
                        {
                            pdbStream = await TryReadPackageFileAsync(context, context.SymbolPackage, pdbPath).ConfigureAwait(false);
                        }

                        if (pdbStream is not null)
                        {
                            metadataReaderProvider = MetadataReaderProvider.FromPortablePdbStream(pdbStream);
                        }

                        // load pdb from the symbol server
                        if (metadataReaderProvider is null)
                        {
                            // Portable PDBs, see: https://github.com/dotnet/symstore/blob/83032682c049a2b879790c615c27fbc785b254eb/src/Microsoft.SymbolStore/KeyGenerators/PortablePDBFileKeyGenerator.cs#L84
                            // Windows PDBs, see: https://github.com/dotnet/symstore/blob/83032682c049a2b879790c615c27fbc785b254eb/src/Microsoft.SymbolStore/KeyGenerators/PDBFileKeyGenerator.cs#L52
                            // codeViewEntry was selected with IsPortableCodeView, so the key always uses the portable form
                            var symbolId = codeViewData.Guid.ToString("N", CultureInfo.InvariantCulture) + "FFFFFFFF";
                            var pdbFileName = Path.GetFileName(pdbPath);
                            var checksumHeaders = GetSymbolChecksumHeaders(pdbChecksums.Select(checksum => (checksum.AlgorithmName, checksum.Checksum)));

                            foreach (var symbolServer in context.SymbolServers)
                            {
                                foreach (var checksumHeader in checksumHeaders)
                                {
                                    var url = symbolServer + pdbFileName + "/" + symbolId + "/" + pdbFileName;
                                    try
                                    {
                                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                                        if (checksumHeader is not null)
                                        {
                                            request.Headers.Add("SymbolChecksum", checksumHeader);
                                        }

                                        using var response = await context.SendHttpRequestAsync(request, context.CancellationToken).ConfigureAwait(false);
                                        if (response.IsSuccessStatusCode)
                                        {
                                            metadataReaderProvider = await ReadSymbolServerResponseAsync(response, context.MaxFileSize, context.CancellationToken).ConfigureAwait(false);
                                            break;
                                        }
                                    }
                                    catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                                    {
                                        throw;
                                    }
                                    catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                                    {
                                        // HttpClient reports its own timeout with an OperationCanceledException.
                                        // The symbols may be on the next server, and this server would fail the same way with another checksum.
                                        symbolServerErrors ??= [];
                                        symbolServerErrors.Add($"'{url}': {ex.Message}");
                                        break;
                                    }
                                }

                                if (metadataReaderProvider is not null)
                                    break;
                            }
                        }

                        // Ensure the pdb is valid for the dll
                        if (metadataReaderProvider is not null)
                        {
                            DebugMetadataHeader? pdbHeader;
                            try
                            {
                                pdbHeader = metadataReaderProvider.GetMetadataReader().DebugMetadataHeader;
                            }
                            catch (Exception ex) when (IsInvalidImageException(ex))
                            {
                                ReportFullPdb(context, item);
                                continue;
                            }

                            if (pdbHeader is null)
                            {
                                metadataReaderProvider = null;
                            }
                            else
                            {
                                // Compute assembly content id
                                var id = new BlobContentId(codeViewData.Guid, codeViewEntry.Stamp);

                                if (new BlobContentId(pdbHeader.Id) != id)
                                {
                                    context.ReportError(ErrorCodes.PdbDoesNotMatchAssembly, $"Symbol file does not match the assembly", fileName: item);
                                    continue;
                                }
                            }
                        }
                    }

                    if (metadataReaderProvider is null)
                    {
                        if (PackageFileExists(context.Package, pdbPath) || (context.SymbolPackage is not null && PackageFileExists(context.SymbolPackage, pdbPath)))
                        {
                            ReportFullPdb(context, item);
                            continue;
                        }

                        var symbolsNotFoundMessage = symbolServerErrors is null
                            ? "Symbol file not found"
                            : "Symbol file not found (cannot get it from the symbol server " + string.Join(", ", symbolServerErrors) + ")";
                        context.ReportError(ErrorCodes.SymbolsNotFound, symbolsNotFoundMessage, fileName: item);
                        continue;
                    }

                    SymbolFile symbols;
                    try
                    {
                        symbols = ReadSymbolFile(metadataReaderProvider.GetMetadataReader());
                    }
                    catch (Exception ex) when (IsInvalidImageException(ex))
                    {
                        ReportFullPdb(context, item);
                        continue;
                    }

                    if (string.IsNullOrEmpty(symbols.CompilerVersion))
                    {
                        // The F# compiler does not write the compiler flags
                        if (!symbols.IsFSharp)
                        {
                            context.ReportError(ErrorCodes.CompilerFlagsNotPresent, "Compiler flags not present", fileName: item, helpText: "Use at least .NET SDK 5.0.300 to use a compiler that adds compiler flags to the PDB files.");
                        }
                    }
                    else if (!int.TryParse(symbols.CompilerVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var compilerVersion))
                    {
                        context.ReportError(ErrorCodes.InvalidCompilerVersion, $"Compiler version '{symbols.CompilerVersion}' is invalid", fileName: item);
                    }
                    else if (compilerVersion < 2)
                    {
                        context.ReportError(ErrorCodes.CompilerDoesNotSupportReproducibleBuilds, "Compiler is too old and does not support reproducible builds", fileName: item, helpText: "Use at least .NET SDK 2.1.300");
                    }

                    await ValidateDocumentsAsync(context, item, symbols, downloader).ConfigureAwait(false);
                }
                finally
                {
                    peReader?.Dispose();

                    metadataReaderProvider?.Dispose();
                    if (pdbStream is not null)
                    {
                        await pdbStream.DisposeAsync().ConfigureAwait(false);
                    }

                    if (dllStream is not null)
                    {
                        await dllStream.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
    }

    private static async Task ValidateDocumentsAsync(NuGetPackageValidationContext context, string assembly, SymbolFile symbols, SourceFileDownloader downloader)
    {
        // Start all the downloads first, then report the errors in the order of the documents
        var downloadFiles = !context.IsRuleExcluded(ErrorCodes.UrlIsNotAccessible) && !context.IsRuleExcluded(ErrorCodes.FileHashIsNotValid);
        var downloads = new Task<SourceFileDownloader.SourceFile>?[symbols.Documents.Count];
        if (downloadFiles)
        {
            var remainingDownloads = context.MaxSourceFilesPerAssembly ?? int.MaxValue;
            for (var i = 0; i < downloads.Length && remainingDownloads > 0; i++)
            {
                var document = symbols.Documents[i];
                if (!document.IsEmbedded && TryCreateAbsoluteUri(document.Url, out var uri))
                {
                    downloads[i] = downloader.DownloadAsync(uri);
                    remainingDownloads--;
                }
            }

            // When the validation is canceled, no download must be in progress once the method returns
            await Task.WhenAll(downloads.OfType<Task>()).ConfigureAwait(false);
        }

        for (var i = 0; i < downloads.Length; i++)
        {
            var document = symbols.Documents[i];
            if (!DeterministicFileNameRegex().IsMatch(document.Name))
            {
                context.ReportError(ErrorCodes.NonDeterministic, $"Symbol file contains non-deterministic file path '{document.Name}'", fileName: assembly);
            }

            if (document.IsEmbedded)
                continue;

            if (document.Url is null)
            {
                var reason = symbols.SourceLinkError is null ? "" : $" (the Source Link data is not valid: {symbols.SourceLinkError})";
                context.ReportError(ErrorCodes.SourceFileNotAccessible, $"Source file '{document.Name}' is not accessible from the symbols{reason}", fileName: assembly);
                continue;
            }

            if (!downloadFiles)
                continue;

            if (downloads[i] is not { } download)
            {
                // The file is not downloaded when the maximum number of files is reached
                if (!TryCreateAbsoluteUri(document.Url, out _))
                {
                    context.ReportError(ErrorCodes.UrlIsNotAccessible, $"Source file '{document.Url}' is not a valid uri", fileName: assembly);
                }

                continue;
            }

            var file = await download.ConfigureAwait(false);
            if (!file.IsAccessible)
            {
                context.ReportError(ErrorCodes.UrlIsNotAccessible, $"Source file '{document.Url}' is not accessible{file.Error}", fileName: assembly);
            }
            else if (document.HashAlgorithm != HashAlgorithmSha1 && document.HashAlgorithm != HashAlgorithmSha256)
            {
                context.ReportError(ErrorCodes.NotSupportedHashAlgorithm, $"Source file '{document.Url}' hash algorithm '{document.HashAlgorithm}' is not supported", fileName: assembly);
            }
            else if (!(document.HashAlgorithm == HashAlgorithmSha1 ? file.Hashes.MatchSha1(document.Hash) : file.Hashes.MatchSha256(document.Hash)))
            {
                context.ReportError(ErrorCodes.FileHashIsNotValid, $"Source file '{document.Url}' hash differ from the expected hash", fileName: assembly);
            }
        }
    }

    /// <summary>Reads the portable PDB that a symbol server returns.</summary>
    /// <exception cref="InvalidDataException">The response is not a portable PDB, its content is corrupted, or it is larger than <paramref name="maxSize"/>.</exception>
    private static async Task<MetadataReaderProvider> ReadSymbolServerResponseAsync(HttpResponseMessage response, int maxSize, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            if (!await TryCopyToAsync(stream, content, maxSize, cancellationToken).ConfigureAwait(false))
                throw CreateTooLargeException("The response", maxSize);
        }

        content.Seek(0, SeekOrigin.Begin);

        MetadataReaderProvider? provider = null;
        try
        {
            provider = MetadataReaderProvider.FromPortablePdbStream(content, MetadataStreamOptions.PrefetchMetadata);

            // A server can answer with something else, such as a sign-in page
            if (provider.GetMetadataReader().DebugMetadataHeader is not null)
                return provider;
        }
        catch (Exception ex) when (IsInvalidImageException(ex))
        {
        }

        provider?.Dispose();
        throw new InvalidDataException("The response is not a portable PDB");
    }

    private static void ReportFullPdb(NuGetPackageValidationContext context, string assembly)
    {
        context.ReportError(ErrorCodes.FullPdb, "Symbol file is not a portable PDB", fileName: assembly,
            helpText: "Update the csproj file with '<DebugType>Portable</DebugType>' or '<DebugType>embedded</DebugType>' (https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-options/code-generation?WT.mc_id=DT-MVP-5003978#debugtype)");
    }

    /// <summary>Builds the SymbolChecksum header values to try for one assembly. The symbol server URL does not depend on
    /// the checksum, so an assembly without any valid PdbChecksum debug directory entry must still be looked up, with no header.</summary>
    internal static List<string?> GetSymbolChecksumHeaders(IEnumerable<(string AlgorithmName, ImmutableArray<byte> Checksum)> checksums)
    {
        var headers = new List<string?>();
        foreach (var (algorithmName, checksum) in checksums)
        {
            // The name comes from the assembly, and a header cannot contain all the characters
            if (algorithmName.AsSpan().ContainsAnyExceptInRange('!', '~'))
                continue;

            headers.Add(algorithmName + ":" + Convert.ToHexString(checksum.AsSpan()));
        }

        if (headers.Count == 0)
        {
            headers.Add(null);
        }

        return headers;
    }

    /// <summary>Indicates whether a file is a .NET assembly that is not a satellite assembly. An executable file that is corrupted is
    /// reported, as it can be an assembly.</summary>
    private static bool IsDotNetMainAssembly(NuGetPackageValidationContext context, string fileName, MemoryStream stream)
    {
        var isExecutableFile = stream.GetBuffer().AsSpan(0, (int)stream.Length).StartsWith("MZ"u8);
        try
        {
            using var peReader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!peReader.HasMetadata)
                return false; // File does not have CLI metadata.

            var reader = peReader.GetMetadataReader();
            return reader.IsAssembly && !IsSatelliteAssembly(fileName, reader);
        }
        catch (Exception ex) when (IsInvalidImageException(ex))
        {
            if (isExecutableFile)
            {
                context.ReportError(ErrorCodes.InvalidPackage, $"The file '{fileName}' is corrupted: {ex.Message}", fileName: fileName);
            }

            return false;
        }
    }

    /// <summary>Gets the size of the symbol file that an assembly embeds, once it is decompressed, or 0 when the data is not valid.</summary>
    private static uint GetEmbeddedPdbSize(MemoryStream assembly, DebugDirectoryEntry entry)
    {
        // https://github.com/dotnet/runtime/blob/main/docs/design/specs/PE-COFF.md#embedded-portable-pdb-debug-directory-entry-type-17
        var content = assembly.GetBuffer().AsSpan(0, (int)assembly.Length);
        if (entry.DataPointer < 0 || entry.DataPointer > content.Length)
            return 0;

        var data = content[entry.DataPointer..];
        return data.StartsWith("MPDB"u8) && data.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) : 0;
    }

    /// <summary>Reads everything that the rule checks in a symbol file.</summary>
    /// <remarks>An exception for which <see cref="NuGetPackageValidationRule.IsInvalidImageException"/> returns <see langword="true"/> means that the file is not a portable PDB, or that it is corrupted.</remarks>
    private static SymbolFile ReadSymbolFile(MetadataReader reader)
    {
        SourceLinkJson? sourceLink = null;
        string? sourceLinkError = null;
        try
        {
            sourceLink = GetSourceLink(reader);
        }
        catch (JsonException ex)
        {
            sourceLinkError = ex.Message;
        }

        var documents = new List<SourceDocument>();
        var hasFSharpDocument = false;
        var hasOtherDocument = false;
        foreach (var documentHandle in reader.Documents)
        {
            var document = reader.GetDocument(documentHandle);
            if (document.Name.IsNil || document.Language.IsNil || document.Hash.IsNil || document.HashAlgorithm.IsNil)
                continue;

            if (reader.GetGuid(document.Language) == FSharpLanguageId)
            {
                hasFSharpDocument = true;
            }
            else
            {
                hasOtherDocument = true;
            }

            var name = reader.GetString(document.Name);
            documents.Add(new SourceDocument(
                name,
                IsEmbeddedDocument(reader, documentHandle),
                sourceLink?.GetUrl(name),
                reader.GetGuid(document.HashAlgorithm),
                reader.GetBlobBytes(document.Hash)));
        }

        return new SymbolFile(GetCompilerVersion(reader), hasFSharpDocument && !hasOtherDocument, sourceLinkError, documents);
    }

    private static SourceLinkJson? GetSourceLink(MetadataReader reader)
    {
        var blobHandle = default(BlobHandle);
        foreach (var handle in reader.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
        {
            var cdi = reader.GetCustomDebugInformation(handle);
            if (reader.GetGuid(cdi.Kind) == SourceLinkId)
            {
                blobHandle = cdi.Value;
            }
        }

        if (blobHandle.IsNil)
            return null;

        return SourceLinkJson.Parse(reader.GetBlobBytes(blobHandle));
    }

    private static bool IsEmbeddedDocument(MetadataReader reader, DocumentHandle documentHandle)
    {
        foreach (var cdih in reader.GetCustomDebugInformation(documentHandle))
        {
            var cdi = reader.GetCustomDebugInformation(cdih);
            if (reader.GetGuid(cdi.Kind) == EmbeddedSourceId)
                return true;
        }

        return false;
    }

    private static string? GetCompilerVersion(MetadataReader reader)
    {
        string? version = null;
        foreach (var cdih in reader.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
        {
            var customDebugInformation = reader.GetCustomDebugInformation(cdih);
            if (reader.GetGuid(customDebugInformation.Kind) == CompilerFlagsId)
            {
                var blobReader = reader.GetBlobReader(customDebugInformation.Value);

                // Compiler flag bytes are UTF-8 null-terminated key-value pairs
                var nullIndex = blobReader.IndexOf(0);
                while (nullIndex >= 0)
                {
                    var key = blobReader.ReadUTF8(nullIndex);

                    // Skip the null terminator
                    blobReader.ReadByte();

                    nullIndex = blobReader.IndexOf(0);
                    if (nullIndex < 0)
                        break; // The last key has no value

                    var value = blobReader.ReadUTF8(nullIndex);

                    // Skip the null terminator
                    blobReader.ReadByte();

                    nullIndex = blobReader.IndexOf(0);

                    // key and value now have strings containing serialized compiler flag information
                    if (key == "version")
                    {
                        version = value;
                    }
                }
            }
        }

        return version;
    }

    /// <summary>The content of a symbol file that the rule checks.</summary>
    /// <param name="CompilerVersion">The version of the compiler flags, or <see langword="null"/> when the file does not have them.</param>
    /// <param name="IsFSharp">Whether all the documents are F# files.</param>
    /// <param name="SourceLinkError">The reason why the Source Link data cannot be read.</param>
    /// <param name="Documents">The source files, in the order of the symbol file.</param>
    private sealed record SymbolFile(string? CompilerVersion, bool IsFSharp, string? SourceLinkError, List<SourceDocument> Documents);

    private sealed record SourceDocument(string Name, bool IsEmbedded, string? Url, Guid HashAlgorithm, byte[] Hash);

    [JsonSerializable(typeof(SourceLinkJson))]
    [JsonSourceGenerationOptions(AllowTrailingCommas = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    private sealed partial class SourceLinkContext : JsonSerializerContext
    {
    }

    internal sealed class SourceLinkJson
    {
        private List<Entry>? _entries;

        [JsonPropertyName("documents")]
        public Dictionary<string, string?>? Documents { get; set; }

        /// <summary>Parses the Source Link data of a symbol file.</summary>
        /// <exception cref="JsonException">The data is not valid.</exception>
        public static SourceLinkJson? Parse(ReadOnlySpan<byte> json)
        {
            // The compiler copies the bytes of the file, and the JSON reader does not accept a byte order mark
            var preamble = Encoding.UTF8.Preamble;
            if (json.StartsWith(preamble))
            {
                json = json[preamble.Length..];
            }

            return JsonSerializer.Deserialize(json, SourceLinkContext.Default.SourceLinkJson);
        }

        /// <summary>Maps a document path to its URL, as the debuggers do. A key may contain a single '*' standing for any sequence
        /// of characters, and the matched text, escaped, replaces the first '*' of the URL. The most specific key wins, whatever
        /// the order of the keys, and the paths are compared without case sensitivity.</summary>
        public string? GetUrl(string file)
        {
            _entries ??= CreateEntries(Documents);
            foreach (var entry in _entries)
            {
                if (!entry.HasWildcard)
                {
                    if (string.Equals(entry.Prefix, file, StringComparison.OrdinalIgnoreCase))
                        return entry.Url;

                    continue;
                }

                if (file.Length < entry.Prefix.Length + entry.Suffix.Length)
                    continue;

                if (!file.StartsWith(entry.Prefix, StringComparison.OrdinalIgnoreCase) || !file.EndsWith(entry.Suffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var urlWildcardIndex = entry.Url.IndexOf('*', StringComparison.Ordinal);
                if (urlWildcardIndex < 0)
                    return entry.Url;

                var matchedValue = file[entry.Prefix.Length..(file.Length - entry.Suffix.Length)];
                var escapedValue = string.Join('/', matchedValue.Split('/', '\\').Select(Uri.EscapeDataString));
                return string.Concat(entry.Url.AsSpan(0, urlWildcardIndex), escapedValue, entry.Url.AsSpan(urlWildcardIndex + 1));
            }

            return null;
        }

        private static List<Entry> CreateEntries(Dictionary<string, string?>? documents)
        {
            var result = new List<Entry>();
            foreach (var (key, url) in documents ?? [])
            {
                if (url is null)
                    continue;

                var wildcardIndex = key.IndexOf('*', StringComparison.Ordinal);
                if (wildcardIndex < 0)
                {
                    result.Add(new Entry(key, HasWildcard: false, Suffix: "", url));
                }
                else if (!key.AsSpan(wildcardIndex + 1).Contains('*')) // The Source Link specification allows a single wildcard per key
                {
                    result.Add(new Entry(key[..wildcardIndex], HasWildcard: true, key[(wildcardIndex + 1)..], url));
                }
            }

            // The longest path is the most specific one. The other comparisons make the result independent of the order of the keys.
            result.Sort(static (left, right) =>
            {
                var comparison = (right.Prefix.Length + right.Suffix.Length).CompareTo(left.Prefix.Length + left.Suffix.Length);
                if (comparison == 0)
                {
                    comparison = left.HasWildcard.CompareTo(right.HasWildcard);
                }

                if (comparison == 0)
                {
                    comparison = right.Prefix.Length.CompareTo(left.Prefix.Length);
                }

                if (comparison == 0)
                {
                    comparison = string.CompareOrdinal(left.Prefix, right.Prefix);
                }

                return comparison == 0 ? string.CompareOrdinal(left.Suffix, right.Suffix) : comparison;
            });

            return result;
        }

        private sealed record Entry(string Prefix, bool HasWildcard, string Suffix, string Url);
    }

    [GeneratedRegex("^/_[0-9]*/", RegexOptions.None, matchTimeoutMilliseconds: -1)]
    private static partial Regex DeterministicFileNameRegex();
}
