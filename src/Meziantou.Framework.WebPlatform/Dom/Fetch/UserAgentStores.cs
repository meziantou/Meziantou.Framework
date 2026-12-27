using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The stores of the user agents that share a <see cref="DocumentLoader"/> (the HTTP cache, the compression dictionaries). A
/// user agent is identified by its <see cref="CookieJar"/>: the browsing contexts with different cookie jars do not share the
/// responses, which depend on the cookies. The ones without cookie jar share one store. Neither the loader nor the cookie
/// jar is kept alive.
/// </summary>
internal sealed class UserAgentStores<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(Func<bool, T> factory)
    where T : class
{
    private readonly ConditionalWeakTable<DocumentLoader, T> _withoutCookieJar = [];
    private readonly ConditionalWeakTable<DocumentLoader, ConditionalWeakTable<CookieJar, T>> _byCookieJar = [];

    /// <summary>Gets the store of the requests sent by a loader with the cookies of a jar, or without cookie jar.</summary>
    public T Get(DocumentLoader loader, CookieJar? cookieJar)
    {
        if (cookieJar is null)
            return _withoutCookieJar.GetValue(loader, _ => factory(false));

        return _byCookieJar.GetOrCreateValue(loader).GetValue(cookieJar, _ => factory(true));
    }
}
