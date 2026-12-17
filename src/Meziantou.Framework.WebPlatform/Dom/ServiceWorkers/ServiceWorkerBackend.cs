namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The storage of the service worker registrations (https://w3c.github.io/ServiceWorker/#dfn-scope-to-registration-map)
/// of the browsing contexts, e.g. a SQLite database or <see cref="InMemoryServiceWorkerBackend"/> (see
/// <see cref="BrowsingContextOptions.ServiceWorkers"/>). The backend stores the registrations of each origin, with their
/// installed (waiting) and activated (active) service workers and the scripts of these workers: the library implements
/// the registrations and runs the service workers, and only reads and writes the registrations.
/// </summary>
/// <remarks>
/// <para>
/// The methods are called on the threads of the event loops of the windows and the workers that use the registrations: an
/// implementation must be thread-safe. A registration is saved as a whole (<see cref="SaveRegistration"/>) each time it
/// changes: its waiting or active worker is installed or activated, its last update check time or its navigation preload
/// state changes. A browsing context group calls <see cref="SaveRegistration"/> and <see cref="DeleteRegistration"/> one at a
/// time, in the order of the changes of its registrations: the last call for a registration gives its current state.
/// </para>
/// <para>
/// The browsing contexts that share a backend share the registrations, but each browsing context group runs its own
/// instances of the service workers (as several browser sessions of the same profile): a registration changed by a group is
/// read by the other groups when they look it up for the first time. A registration that a group unregisters (or that a
/// <c>Clear-Site-Data</c> response clears) is removed from all the groups, which do not save it again.
/// </para>
/// </remarks>
public abstract class ServiceWorkerBackend
{
    /// <summary>Returns the registrations of an origin.</summary>
    /// <param name="origin">The serialization of the origin (e.g. <c>https://example.com</c>).</param>
    public abstract IReadOnlyList<StoredServiceWorkerRegistration> GetRegistrations(string origin);

    /// <summary>Saves a registration: replaces the registration with the same <see cref="StoredServiceWorkerRegistration.ScopeUrl"/>, or adds it.</summary>
    /// <param name="origin">The serialization of the origin.</param>
    /// <param name="registration">The registration.</param>
    public abstract void SaveRegistration(string origin, StoredServiceWorkerRegistration registration);

    /// <summary>Deletes the registration of a scope, and returns true, or returns false when there is no such registration.</summary>
    /// <param name="origin">The serialization of the origin.</param>
    /// <param name="scopeUrl">The serialized scope URL of the registration.</param>
    public abstract bool DeleteRegistration(string origin, string scopeUrl);
}

/// <summary>A service worker registration (https://w3c.github.io/ServiceWorker/#dfn-service-worker-registration) stored by a <see cref="ServiceWorkerBackend"/>.</summary>
public sealed class StoredServiceWorkerRegistration
{
    /// <summary>Gets the serialized scope URL (https://w3c.github.io/ServiceWorker/#dfn-scope-url).</summary>
    public required string ScopeUrl { get; init; }

    /// <summary>Gets the update via cache mode: <c>imports</c>, <c>all</c> or <c>none</c> (https://w3c.github.io/ServiceWorker/#dfn-update-via-cache).</summary>
    public string UpdateViaCache { get; init; } = "imports";

    /// <summary>Gets the time of the last update check (https://w3c.github.io/ServiceWorker/#dfn-last-update-check-time), or null.</summary>
    public DateTimeOffset? LastUpdateCheckTime { get; init; }

    /// <summary>Gets whether the navigation preload is enabled (https://w3c.github.io/ServiceWorker/#service-worker-registration-navigation-preload-enabled-flag).</summary>
    public bool NavigationPreloadEnabled { get; init; }

    /// <summary>Gets the value of the <c>Service-Worker-Navigation-Preload</c> header (https://w3c.github.io/ServiceWorker/#service-worker-registration-navigation-preload-header-value).</summary>
    public string NavigationPreloadHeaderValue { get; init; } = "true";

    /// <summary>Gets the installed service worker that waits to be activated, or null.</summary>
    public StoredServiceWorker? Waiting { get; init; }

    /// <summary>Gets the activated service worker, or null.</summary>
    public StoredServiceWorker? Active { get; init; }

    /// <summary>Gets the cookie change subscriptions of the registration (https://cookiestore.spec.whatwg.org/#cookie-change-subscription-list).</summary>
    public IReadOnlyList<StoredCookieChangeSubscription> CookieChangeSubscriptions { get; init; } = [];
}

/// <summary>A cookie change subscription (https://cookiestore.spec.whatwg.org/#cookie-change-subscription) of a <see cref="StoredServiceWorkerRegistration"/>.</summary>
public sealed class StoredCookieChangeSubscription
{
    /// <summary>Gets the name of the cookies, or null for any name.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the serialized URL of the cookies.</summary>
    public required string Url { get; init; }
}

/// <summary>An installed or activated service worker (https://w3c.github.io/ServiceWorker/#dfn-service-worker) stored by a <see cref="ServiceWorkerBackend"/>.</summary>
public sealed class StoredServiceWorker
{
    /// <summary>Gets the identifier of the service worker, unique in its registration.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the serialized URL of the script (https://w3c.github.io/ServiceWorker/#dfn-script-url).</summary>
    public required string ScriptUrl { get; init; }

    /// <summary>Gets the type of the script: <c>classic</c> or <c>module</c>.</summary>
    public string Type { get; init; } = "classic";

    /// <summary>Gets whether the service worker was activated (<c>activated</c>) or only installed (<c>installed</c>).</summary>
    public string State { get; init; } = "installed";

    /// <summary>Gets whether the classic scripts imported flag is set (https://w3c.github.io/ServiceWorker/#dfn-classic-scripts-imported-flag).</summary>
    public bool ClassicScriptsImported { get; init; }

    /// <summary>Gets the types of the events the service worker handles (https://w3c.github.io/ServiceWorker/#dfn-set-of-event-types-to-handle), e.g. <c>fetch</c>.</summary>
    public IReadOnlyList<string> EventTypesToHandle { get; init; } = [];

    /// <summary>Gets the responses of the scripts of the service worker (https://w3c.github.io/ServiceWorker/#dfn-script-resource-map): its main script and the scripts it imports.</summary>
    public IReadOnlyList<StoredServiceWorkerScript> Scripts { get; init; } = [];

    /// <summary>Gets the URLs of the scripts imported by the service worker (https://w3c.github.io/ServiceWorker/#dfn-set-of-used-scripts).</summary>
    public IReadOnlyList<string> UsedScriptUrls { get; init; } = [];

    /// <summary>Gets the rules registered by <c>InstallEvent.addRoutes()</c> (https://w3c.github.io/ServiceWorker/#dfn-list-of-router-rules), in order.</summary>
    public IReadOnlyList<StoredServiceWorkerRouterRule> RouterRules { get; init; } = [];
}

/// <summary>A rule of the static routing API (https://w3c.github.io/ServiceWorker/#dictdef-routerrule) of a <see cref="StoredServiceWorker"/>.</summary>
public sealed class StoredServiceWorkerRouterRule
{
    /// <summary>Gets the condition of the requests handled by the rule.</summary>
    public required StoredServiceWorkerRouterCondition Condition { get; init; }

    /// <summary>Gets the source: <c>network</c>, <c>cache</c>, <c>fetch-event</c> or <c>race-network-and-fetch-handler</c>.</summary>
    public required string Source { get; init; }

    /// <summary>Gets the name of the cache of a <c>cache</c> source, or null to look up every cache.</summary>
    public string? CacheName { get; init; }
}

/// <summary>
/// The condition of a <see cref="StoredServiceWorkerRouterRule"/> (https://w3c.github.io/ServiceWorker/#dictdef-routercondition).
/// A null member is not present; <see cref="Or"/> and <see cref="Not"/> are not combined with the other members.
/// </summary>
public sealed class StoredServiceWorkerRouterCondition
{
    /// <summary>Gets the URL pattern, or null.</summary>
    public StoredServiceWorkerUrlPattern? UrlPattern { get; init; }

    /// <summary>Gets the normalized method (e.g. <c>POST</c>), or null.</summary>
    public string? RequestMethod { get; init; }

    /// <summary>Gets the mode (e.g. <c>no-cors</c>), or null.</summary>
    public string? RequestMode { get; init; }

    /// <summary>Gets the destination (e.g. <c>script</c>, or the empty string), or null.</summary>
    public string? RequestDestination { get; init; }

    /// <summary>Gets the running status: <c>running</c> or <c>not-running</c>, or null.</summary>
    public string? RunningStatus { get; init; }

    /// <summary>Gets the conditions of which one must match, or null.</summary>
    public IReadOnlyList<StoredServiceWorkerRouterCondition>? Or { get; init; }

    /// <summary>Gets the condition that must not match, or null.</summary>
    public StoredServiceWorkerRouterCondition? Not { get; init; }
}

/// <summary>The URL pattern of a <see cref="StoredServiceWorkerRouterCondition"/>: the pattern strings of its components (https://urlpattern.spec.whatwg.org/#url-pattern-struct).</summary>
public sealed class StoredServiceWorkerUrlPattern
{
    /// <summary>Gets the pattern of the protocol.</summary>
    public string Protocol { get; init; } = "*";

    /// <summary>Gets the pattern of the username.</summary>
    public string Username { get; init; } = "*";

    /// <summary>Gets the pattern of the password.</summary>
    public string Password { get; init; } = "*";

    /// <summary>Gets the pattern of the hostname.</summary>
    public string Hostname { get; init; } = "*";

    /// <summary>Gets the pattern of the port.</summary>
    public string Port { get; init; } = "*";

    /// <summary>Gets the pattern of the pathname.</summary>
    public string Pathname { get; init; } = "*";

    /// <summary>Gets the pattern of the search.</summary>
    public string Search { get; init; } = "*";

    /// <summary>Gets the pattern of the hash.</summary>
    public string Hash { get; init; } = "*";

    /// <summary>Gets whether the pattern ignores the case (https://urlpattern.spec.whatwg.org/#dom-urlpatternoptions-ignorecase).</summary>
    public bool IgnoreCase { get; init; }
}

/// <summary>A response of the script resource map of a <see cref="StoredServiceWorker"/>.</summary>
public sealed class StoredServiceWorkerScript
{
    /// <summary>Gets the serialized URL of the request of the script (the key of the map).</summary>
    public required string Url { get; init; }

    /// <summary>Gets the serialized URL of the response (after the redirects), or null when it is <see cref="Url"/>.</summary>
    public string? ResponseUrl { get; init; }

    /// <summary>Gets the status.</summary>
    public int Status { get; init; } = 200;

    /// <summary>Gets the status message.</summary>
    public string StatusText { get; init; } = "";

    /// <summary>Gets the headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>Gets the body.</summary>
    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>Gets the address space of the server of the script (see <see cref="DocumentResource.AddressSpace"/>), or null when it is not known.</summary>
    public IPAddressSpace? AddressSpace { get; init; }
}
