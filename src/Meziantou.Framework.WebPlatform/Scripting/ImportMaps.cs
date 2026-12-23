using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// An import map (https://html.spec.whatwg.org/multipage/webappapis.html#import-maps): the module specifier maps of the
/// top-level imports and of the scopes, and the integrity metadata of the modules. The values of the specifier maps are the
/// serialized URLs, or null for the mappings that fail to resolve.
/// </summary>
internal sealed class ImportMap
{
    /// <summary>The top-level imports.</summary>
    public ImportMapEntries<string?> Imports { get; init; } = new();

    /// <summary>The scopes: the specifier map of each serialized URL prefix.</summary>
    public ImportMapEntries<ImportMapEntries<string?>> Scopes { get; } = new();

    /// <summary>The integrity metadata of the modules, by serialized URL (https://html.spec.whatwg.org/multipage/webappapis.html#concept-import-map-integrity).</summary>
    public Dictionary<string, string> Integrity { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The resolved module set of the global object (https://html.spec.whatwg.org/multipage/webappapis.html#resolved-module-set):
    /// the specifiers that were resolved, which the import maps registered afterwards cannot change.
    /// </summary>
    public ResolvedModuleSet ResolvedModuleSet { get; } = new();
}

/// <summary>
/// The entries of an ordered map of an import map: an entry is found by its key, and the entries are enumerated in descending
/// code unit order of their keys. They are sorted when they are enumerated, so that a page can register many import maps
/// without sorting the entries for each of them.
/// </summary>
internal sealed class ImportMapEntries<T> : IEnumerable<KeyValuePair<string, T>>
{
    private readonly Dictionary<string, T> _entries = new(StringComparer.Ordinal);
    private List<KeyValuePair<string, T>>? _sorted;

    public int Count => _entries.Count;

    /// <summary>Sets the value of an entry (the last value of a duplicate key wins).</summary>
    public void Set(string key, T value)
    {
        _entries[key] = value;
        _sorted = null;
    }

    /// <summary>Adds an entry, unless the key exists.</summary>
    public void TryAdd(string key, T value)
    {
        if (_entries.TryAdd(key, value))
        {
            _sorted = null;
        }
    }

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out T value) => _entries.TryGetValue(key, out value);

    public List<KeyValuePair<string, T>>.Enumerator GetEnumerator()
    {
        if (_sorted is null)
        {
            var sorted = _entries.ToList();
            sorted.Sort((a, b) => string.CompareOrdinal(b.Key, a.Key));
            _sorted = sorted;
        }

        return _sorted.GetEnumerator();
    }

    IEnumerator<KeyValuePair<string, T>> IEnumerable<KeyValuePair<string, T>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// The specifiers that a global object resolved (the specifier resolution records,
/// https://html.spec.whatwg.org/multipage/webappapis.html#specifier-resolution-record), by the serialized base URL of the script
/// that resolved them. They are sorted: the mappings of an import map look for the specifiers that start with their key.
/// </summary>
internal sealed class ResolvedModuleSet
{
    private readonly SpecifierSet _specifiers = new();
    private readonly Dictionary<string, SpecifierSet> _specifiersByBaseUrl = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _baseUrls = new(StringComparer.Ordinal);

    /// <summary>Adds a record.</summary>
    /// <param name="serializedBaseUrl">The serialized base URL of the script that resolved the specifier.</param>
    /// <param name="specifier">The normalized specifier.</param>
    /// <param name="isUrlLikeAndNotSpecial">Whether the specifier is a URL whose scheme is not special (the prefixes of the import maps do not apply to it).</param>
    public void Add(string serializedBaseUrl, string specifier, bool isUrlLikeAndNotSpecial)
    {
        if (!_specifiersByBaseUrl.TryGetValue(serializedBaseUrl, out var specifiers))
        {
            specifiers = new SpecifierSet();
            _specifiersByBaseUrl.Add(serializedBaseUrl, specifiers);
            _baseUrls.Add(serializedBaseUrl);
        }

        if (specifiers.Add(specifier, isUrlLikeAndNotSpecial))
        {
            _specifiers.Add(specifier, isUrlLikeAndNotSpecial);
        }
    }

    /// <summary>Whether a mapping applies to a specifier that was resolved by any script.</summary>
    public bool IsResolved(string specifierKey) => _specifiers.IsMatched(specifierKey);

    /// <summary>The sets of the specifiers resolved by the scripts of a scope.</summary>
    public List<SpecifierSet> GetSpecifiersOfScope(string scopePrefix)
    {
        if (!scopePrefix.EndsWith('/', StringComparison.Ordinal))
            return _specifiersByBaseUrl.TryGetValue(scopePrefix, out var specifiers) ? [specifiers] : [];

        return StringsStartingWith(_baseUrls, scopePrefix).Where(baseUrl => baseUrl.StartsWith(scopePrefix, StringComparison.Ordinal)).Select(baseUrl => _specifiersByBaseUrl[baseUrl]).ToList();
    }

    /// <summary>
    /// The strings of a set (in ordinal order) that start with a prefix that ends with a slash, followed by the prefix whose slash
    /// is replaced with the next character when the set contains it (e.g. "a0" for "a/"): the bounds of the view are inclusive.
    /// </summary>
    private static SortedSet<string> StringsStartingWith(SortedSet<string> strings, string prefix) => strings.GetViewBetween(prefix, prefix[..^1] + (char)('/' + 1));

    /// <summary>A set of resolved specifiers.</summary>
    internal sealed class SpecifierSet
    {
        private readonly HashSet<string> _specifiers = new(StringComparer.Ordinal);

        // The specifiers that a mapping whose key is a prefix (it ends with a slash) applies to
        private readonly SortedSet<string> _prefixableSpecifiers = new(StringComparer.Ordinal);

        /// <summary>Adds a specifier; returns false when the set contains it (a specifier is always special or not).</summary>
        public bool Add(string specifier, bool isUrlLikeAndNotSpecial)
        {
            if (!_specifiers.Add(specifier))
                return false;

            if (!isUrlLikeAndNotSpecial)
            {
                _prefixableSpecifiers.Add(specifier);
            }

            return true;
        }

        /// <summary>Whether the key of a mapping is a specifier of the set, or the prefix of one.</summary>
        public bool IsMatched(string specifierKey)
        {
            if (_specifiers.Contains(specifierKey))
                return true;

            return specifierKey.EndsWith('/', StringComparison.Ordinal)
                && StringsStartingWith(_prefixableSpecifiers, specifierKey).Min is { } first
                && first.StartsWith(specifierKey, StringComparison.Ordinal);
        }
    }
}

/// <summary>The resolution of the module specifiers (https://html.spec.whatwg.org/multipage/webappapis.html#resolve-a-module-specifier).</summary>
internal static class ModuleSpecifierResolution
{
    /// <summary>
    /// Resolves a module specifier, relative to the base URL of the referring script (or of the document), with the import
    /// map of the global object. Throws a <see cref="TypeErrorException"/> when the specifier is a bare specifier that is not mapped,
    /// or when the mapping is blocked.
    /// </summary>
    public static string Resolve(GlobalScope window, string specifier, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        var baseRecord = UrlParser.Parse(baseUrl ?? window.ApiBaseUrl.Serialize(), baseUrl: null) ?? window.ApiBaseUrl;
        var importMap = window.ImportMap;
        var serializedBaseUrl = baseRecord.Serialize();
        var asUrl = ResolveUrlLikeSpecifier(specifier, baseRecord);
        var normalizedSpecifier = asUrl?.Serialize() ?? specifier;
        string? result = null;
        foreach (var (scopePrefix, scopeImports) in importMap.Scopes)
        {
            if (scopePrefix == serializedBaseUrl || (scopePrefix.EndsWith('/', StringComparison.Ordinal) && serializedBaseUrl.StartsWith(scopePrefix, StringComparison.Ordinal)))
            {
                result = ResolveImportsMatch(normalizedSpecifier, asUrl, scopeImports);
                if (result is not null)
                    break;
            }
        }

        result ??= ResolveImportsMatch(normalizedSpecifier, asUrl, importMap.Imports) ?? asUrl?.Serialize();
        if (result is null)
            throw new TypeErrorException($"Failed to resolve module specifier '{specifier}': relative references must start with '/', './' or '../'");

        // https://html.spec.whatwg.org/multipage/webappapis.html#add-module-to-resolved-module-set: the resolution of the
        // specifier cannot be changed by the import maps registered afterwards (only the windows have import maps)
        if (window is Window)
        {
            importMap.ResolvedModuleSet.Add(serializedBaseUrl, normalizedSpecifier, isUrlLikeAndNotSpecial: asUrl is { IsSpecial: false });
        }

        return result;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#resolving-a-module-integrity-metadata: the integrity metadata
    /// that the import map of the global object gives to the URL of a module, or the empty string.
    /// </summary>
    public static string ResolveIntegrityMetadata(GlobalScope global, string url) => global.ImportMap.Integrity.GetValueOrDefault(url, "");

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#resolving-a-url-like-module-specifier</summary>
    private static UrlRecord? ResolveUrlLikeSpecifier(string specifier, UrlRecord baseUrl)
    {
        if (specifier.StartsWith('/', StringComparison.Ordinal) || specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal))
            return UrlParser.Parse(specifier, baseUrl);

        return UrlParser.Parse(specifier, baseUrl: null);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#resolving-an-imports-match</summary>
    private static string? ResolveImportsMatch(string normalizedSpecifier, UrlRecord? asUrl, ImportMapEntries<string?> specifierMap)
    {
        foreach (var (specifierKey, resolutionResult) in specifierMap)
        {
            if (specifierKey == normalizedSpecifier)
                return resolutionResult ?? throw new TypeErrorException($"The module specifier '{normalizedSpecifier}' is blocked by the import map");

            if (specifierKey.EndsWith('/', StringComparison.Ordinal) && normalizedSpecifier.StartsWith(specifierKey, StringComparison.Ordinal) && (asUrl is null || asUrl.IsSpecial))
            {
                if (resolutionResult is null)
                    throw new TypeErrorException($"The module specifier '{normalizedSpecifier}' is blocked by the import map");

                var afterPrefix = normalizedSpecifier[specifierKey.Length..];
                var url = UrlParser.Parse(afterPrefix, UrlParser.Parse(resolutionResult, baseUrl: null));
                if (url is null)
                    throw new TypeErrorException($"The module specifier '{normalizedSpecifier}' cannot be resolved with the import map");

                var serialized = url.Serialize();
                if (!serialized.StartsWith(resolutionResult, StringComparison.Ordinal))
                    throw new TypeErrorException($"The module specifier '{normalizedSpecifier}' backtracks above its prefix in the import map");

                return serialized;
            }
        }

        return null;
    }

    /// <summary>
    /// Parses an import map string (https://html.spec.whatwg.org/multipage/webappapis.html#parse-an-import-map-string).
    /// Throws a <see cref="TypeErrorException"/> (or a <see cref="JsonException"/> for a syntax error) when the JSON is not an
    /// object or its imports or scopes are not objects. The invalid entries are ignored.
    /// </summary>
    public static ImportMap Parse(string input, UrlRecord baseUrl)
    {
        using var document = JsonDocument.Parse(Html.SpeculationRuleSet.ReplaceLoneSurrogates(input));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new TypeErrorException("The import map must be a JSON object");

        if (root.TryGetProperty("imports", out var imports) && imports.ValueKind != JsonValueKind.Object)
            throw new TypeErrorException("The imports of the import map must be a JSON object");

        var importMap = new ImportMap { Imports = imports.ValueKind == JsonValueKind.Object ? NormalizeSpecifierMap(imports, baseUrl) : new() };

        if (root.TryGetProperty("scopes", out var scopes))
        {
            if (scopes.ValueKind != JsonValueKind.Object)
                throw new TypeErrorException("The scopes of the import map must be a JSON object");

            foreach (var scope in scopes.EnumerateObject())
            {
                if (scope.Value.ValueKind != JsonValueKind.Object)
                    throw new TypeErrorException($"The scope '{scope.Name}' of the import map must be a JSON object");

                if (UrlParser.Parse(scope.Name, baseUrl) is not { } scopePrefixUrl)
                    continue;

                importMap.Scopes.Set(scopePrefixUrl.Serialize(), NormalizeSpecifierMap(scope.Value, baseUrl));
            }
        }

        // https://html.spec.whatwg.org/multipage/webappapis.html#normalizing-a-module-integrity-map: the keys are resolved as
        // URL-like specifiers; the entries whose key cannot be resolved or whose value is not a string are ignored
        if (root.TryGetProperty("integrity", out var integrity))
        {
            if (integrity.ValueKind != JsonValueKind.Object)
                throw new TypeErrorException("The integrity of the import map must be a JSON object");

            foreach (var entry in integrity.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String && ResolveUrlLikeSpecifier(entry.Name, baseUrl) is { } resolvedUrl)
                {
                    importMap.Integrity[resolvedUrl.Serialize()] = entry.Value.GetString()!;
                }
            }
        }

        return importMap;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#sorting-and-normalizing-a-module-specifier-map</summary>
    private static ImportMapEntries<string?> NormalizeSpecifierMap(JsonElement map, UrlRecord baseUrl)
    {
        var normalized = new ImportMapEntries<string?>();
        foreach (var entry in map.EnumerateObject())
        {
            // The specifier key: the empty string is ignored, a URL-like specifier is normalized
            if (entry.Name.Length == 0)
                continue;

            var normalizedKey = ResolveUrlLikeSpecifier(entry.Name, baseUrl)?.Serialize() ?? entry.Name;
            if (entry.Value.ValueKind != JsonValueKind.String)
            {
                normalized.Set(normalizedKey, null);
                continue;
            }

            var addressUrl = ResolveUrlLikeSpecifier(entry.Value.GetString()!, baseUrl);
            if (addressUrl is null || (entry.Name.EndsWith('/', StringComparison.Ordinal) && !addressUrl.Serialize().EndsWith('/', StringComparison.Ordinal)))
            {
                normalized.Set(normalizedKey, null);
                continue;
            }

            normalized.Set(normalizedKey, addressUrl.Serialize());
        }

        return normalized;
    }

    /// <summary>
    /// Merges a new import map into the import map of the window (https://html.spec.whatwg.org/multipage/webappapis.html#merge-existing-and-new-import-maps):
    /// the existing mappings win, and the new mappings that would change the resolution of a specifier that was already
    /// resolved (the resolved module set) are ignored.
    /// </summary>
    public static void Merge(ImportMap existing, ImportMap newImportMap)
    {
        foreach (var (scopePrefix, newScopeImports) in newImportMap.Scopes)
        {
            if (!existing.Scopes.TryGetValue(scopePrefix, out var existingScope))
            {
                existingScope = new ImportMapEntries<string?>();
                existing.Scopes.Set(scopePrefix, existingScope);
            }

            // The rules of the scope that apply to a specifier already resolved by a script of the scope are ignored
            var resolvedSpecifiers = existing.ResolvedModuleSet.GetSpecifiersOfScope(scopePrefix);
            foreach (var (specifierKey, address) in newScopeImports)
            {
                if (!resolvedSpecifiers.Exists(specifiers => specifiers.IsMatched(specifierKey)))
                {
                    existingScope.TryAdd(specifierKey, address);
                }
            }
        }

        foreach (var (url, integrity) in newImportMap.Integrity)
        {
            existing.Integrity.TryAdd(url, integrity);
        }

        // The top-level rules that apply to a specifier that was already resolved are ignored. The specification removes the
        // rules whose specifier starts with the resolved specifier, but the browsers remove the rules that match it (the
        // specifier itself, or a prefix of it), as for the scopes: a prefix rule cannot change a resolved specifier either
        foreach (var (specifierKey, address) in newImportMap.Imports)
        {
            if (!existing.ResolvedModuleSet.IsResolved(specifierKey))
            {
                existing.Imports.TryAdd(specifierKey, address);
            }
        }
    }
}
