using System.Diagnostics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;
using Meziantou.Framework.WebPlatform.Xml;

namespace Meziantou.Framework.WebPlatform.Xslt;

/// <summary>
/// Loads the stylesheets of xsl:include and xsl:import, and the documents of document(), with the fetch of a document: the
/// requests are synchronous, same-origin (as in the browsers, a cross-origin stylesheet or document is not loaded) and checked
/// by the content security policies of the document. The stylesheets have the destination <c>xslt</c>, a script-like
/// destination (<c>script-src-elem</c>); as in Chromium, the documents of document() are checked by <c>connect-src</c>.
/// The loads of a loader (the ones of a compilation and of a transformation) end with the timeout of the XSLT options
/// (<see cref="XsltOptions.Timeout"/>), counted from the first one: a load that does not complete in time fails.
/// </summary>
internal sealed class XsltDocumentLoader(Document document, bool parserInserted = false) : IXsltDocumentLoader
{
    // The time of the first load (Stopwatch.GetTimestamp), or 0
    private long _firstLoadTimestamp;

    public Document? Load(UrlRecord url, XsltLoadPurpose purpose)
    {
        if (document.BrowsingContext is not { } browsingContext || (browsingContext.Options.DocumentLoader is null && url.Scheme is not ("data" or "blob")))
            return null;

        if (_firstLoadTimestamp == 0)
        {
            _firstLoadTimestamp = Stopwatch.GetTimestamp();
        }

        var timeout = browsingContext.Options.Xslt.Timeout;
        var remaining = timeout - Stopwatch.GetElapsedTime(_firstLoadTimestamp);
        if (remaining <= TimeSpan.Zero)
            return null;

        var request = SubresourceFetching.CreateRequest(document, url, purpose == XsltLoadPurpose.Stylesheet ? RequestDestination.Xslt : RequestDestination.Empty, cors: false, referrerPolicy: "", initiator: null);
        request.Mode = RequestMode.SameOrigin;
        request.CredentialsMode = FetchCredentialsMode.SameOrigin;
        request.Synchronous = true;
        request.ParserInserted = parserInserted;
        FetchResponse response;
        using var deadline = remaining is { } duration ? new CancellationTokenSource(duration) : null;
        try
        {
            response = Fetching.FetchAsync(request, deadline?.Token ?? CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (response.IsNetworkError || response.ToDocumentResource() is not { IsOkStatus: true } resource)
            return null;

        string text;
        try
        {
            text = resource.Content ?? XmlByteDecoder.Decode(resource.ContentBytes!.Value.Span);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }

        return Parse(text, resource.Url ?? url.Serialize());
    }

    /// <summary>Parses a loaded XML document; returns null when it is not well-formed.</summary>
    internal static Document? Parse(string text, string url)
    {
        var result = XmlDocumentParser.CreateDocument(new XmlParserOptions { Url = url, ContentType = "application/xml" });
        return XmlTreeBuilder.Parse(result, result, text) is null ? result : null;
    }
}
