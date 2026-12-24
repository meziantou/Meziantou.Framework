namespace Meziantou.Framework.Http.Caching;

internal enum StoreStatus
{
    /// <summary>The response was stored.</summary>
    Stored,

    /// <summary>The response is complete, or can be read by the caller, but it must not or cannot be stored.</summary>
    NotStored,

    /// <summary>The server failed before the end of the response.</summary>
    ServerFailed,
}
