namespace Meziantou.Framework.Pdf.Tests;

/// <summary>What a server does instead of answering a request.</summary>
public enum TestHttpFailure
{
    /// <summary>The server accepts the request, and never answers.</summary>
    NoResponse,

    /// <summary>The server sends the start of the content, and never ends it.</summary>
    ContentNeverEnds,

    /// <summary>The server closes the connection in the middle of the content.</summary>
    ContentIsCut,

    /// <summary>The server sends bytes without end.</summary>
    ContentIsEndless,

    /// <summary>The server announces a content of several gigabytes.</summary>
    ContentIsAnnouncedTooLarge,
}
