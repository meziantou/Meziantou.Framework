namespace Meziantou.Framework.Http.Caching.InMemory;

internal sealed class InMemoryHttpCachePersistenceData
{
    // The values of a file are not trusted: the nullable annotations are not checked for the items of a collection
    public Dictionary<string, List<HttpCachePersistenceEntry?>?> Entries { get; set; } = new(StringComparer.Ordinal);
}
