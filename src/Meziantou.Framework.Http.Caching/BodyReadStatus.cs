namespace Meziantou.Framework.Http.Caching;

internal enum BodyReadStatus
{
    /// <summary>The whole body was read.</summary>
    Complete,

    /// <summary>The body exceeds the limit.</summary>
    TooLarge,

    /// <summary>The body could not be read until its end.</summary>
    Failed,
}
