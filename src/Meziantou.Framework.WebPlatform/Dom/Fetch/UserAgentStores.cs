using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The stores of the user agents that share a <see cref="DocumentLoader"/> (the HTTP cache, the compression dictionaries). A
/// user agent is identified by its <see cref="CookieJar"/>: the browsing contexts with different cookie jars do not share the
/// responses, which depend on the cookies. The ones without cookie jar share one store. Neither the loader nor the cookie
/// jar is kept alive.
/// </summary>
internal sealed class UserAgentStores<T>(Func<bool, T> factory)
    where T : class
{
    private readonly ConditionalWeakTable<DocumentLoader, LoaderStores> _loaders = [];

    /// <summary>Gets the store of the requests sent by a loader with the cookies of a jar, or without cookie jar.</summary>
    public T Get(DocumentLoader loader, CookieJar? cookieJar)
    {
        var stores = _loaders.GetValue(loader, _ => new LoaderStores(factory(false)));
        return cookieJar is null ? stores.WithoutCookieJar : stores.ByCookieJar.GetValue(cookieJar, _ => factory(true));
    }

    private sealed class LoaderStores(T withoutCookieJar)
    {
        public T WithoutCookieJar { get; } = withoutCookieJar;

        public ConditionalWeakTable<CookieJar, T> ByCookieJar { get; } = [];
    }
}
